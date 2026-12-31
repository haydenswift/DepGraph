from collections import defaultdict, deque
from datetime import datetime
from pathlib import Path
from typing import Literal

from pydantic import BaseModel

from .advisories import AdvisoryError, _version, lookup_advisories_batch
from .dependency_paths import valid_package_id
from .nuget_cache import CacheError, CachedPackage, inspect_cached_package, resolve_cache
from .privacy import read_privacy_settings
from .resolutions import Graph, GraphComparison, ResolutionError, Snapshot, _graph_key, _load, compare_snapshots

_MAX_CANDIDATES = 12
_MAX_CONTROLS = 100
_MAX_PATH_NODES = 50
_MAX_CACHE_PACKAGES = 10
_MAX_DIFF_ITEMS = 100
_MAX_FINDINGS = 200
_MAX_MESSAGES = 50
_MAX_MESSAGE_CHARS = 4096


class RemediationError(Exception):
    pass


class PathNode(BaseModel):
    kind: str
    name: str
    version: str
    project_path: str | None


class Control(BaseModel):
    project: str
    target_framework: str
    runtime_identifier: str | None
    graph_status: str
    root: PathNode
    shortest_path: list[PathNode]
    shortest_path_truncated: bool


class TargetFinding(BaseModel):
    project: str
    target_framework: str
    runtime_identifier: str | None
    version: str | None
    status: Literal["affected", "not_matched", "unknown", "package-absent"]


class DirectChange(BaseModel):
    project: str
    target_framework: str
    runtime_identifier: str | None
    package_id: str
    before_version: str | None
    after_version: str | None
    before_direct: bool
    after_direct: bool
    direction: Literal["added", "removed", "upgrade", "downgrade", "same", "unknown"]


class TestedCandidate(BaseModel):
    snapshot_path: str
    outcome: Literal["removes_package", "outside_affected_range", "still_affected", "unknown", "restore_failed"]
    kind: Literal["parent-upgrade", "parent-change", "direct-override", "direct-upgrade", "direct-change", "combined", "other"]
    restore_status: str
    restore_exit_code: int
    restore_warnings: list[str]
    new_restore_warnings: list[str]
    diagnostics: list[str]
    messages_truncated: bool
    preserves_targets: bool | None
    changed_package_count: int
    direct_changes: list[DirectChange]
    direct_changes_truncated: bool
    target_findings: list[TargetFinding]
    target_findings_truncated: bool
    graph_changes: list[GraphComparison]
    graph_changes_truncated: bool
    notes: list[str]


class LowestTested(BaseModel):
    parent_package: str
    version: str
    snapshot_paths: list[str]


class RemediationResult(BaseModel):
    package_id: str
    advisory_id: str
    baseline_path: str
    advisory_source: str
    dataset_updated_at: datetime
    baseline_coverage: str
    baseline_findings: list[TargetFinding]
    baseline_findings_truncated: bool
    controls: list[Control]
    controls_truncated: bool
    candidates: list[TestedCandidate]
    lowest_tested_parent_versions: list[LowestTested]
    cache_directory: str | None
    cache_packages: list[CachedPackage]
    cache_packages_truncated: bool
    limitations: list[str]


def _package(graph: Graph, package_id: str):
    return next((node for node in graph.nodes if node.kind == "package" and
                 node.name.casefold() == package_id.casefold()), None)


def _finding(graph: Graph, package_id: str, matches: dict[str, str], absent_known: bool = False) -> TargetFinding:
    node = _package(graph, package_id)
    status = matches.get(node.version, "unknown") if node else "package-absent" if absent_known else "unknown"
    return TargetFinding(project=graph.project, target_framework=graph.targetFramework,
                         runtime_identifier=graph.runtimeIdentifier, version=node.version if node else None,
                         status=status)


def _controls(graph: Graph, package_id: str, limit: int) -> tuple[list[Control], bool]:
    target = _package(graph, package_id)
    if target is None:
        return [], False
    nodes = {node.id.casefold(): node for node in graph.nodes}
    incoming = defaultdict(list)
    for edge in graph.edges:
        incoming[edge.target.casefold()].append(edge.source.casefold())
    target_id = target.id.casefold()
    next_node = {target_id: None}
    queue = deque([target_id])
    while queue:
        current = queue.popleft()
        for parent in sorted(incoming[current]):
            if parent not in next_node:
                next_node[parent] = current
                queue.append(parent)

    def describe(node_id: str) -> PathNode:
        node = nodes[node_id]
        return PathNode(kind=node.kind, name=node.name, version=node.version, project_path=node.projectPath)

    result = []
    for root in sorted(graph.roots, key=str.casefold):
        current = root.casefold()
        if current not in next_node:
            continue
        if len(result) >= limit:
            return result, True
        path = []
        while current is not None and len(path) < _MAX_PATH_NODES:
            path.append(describe(current))
            current = next_node[current]
        result.append(Control(project=graph.project, target_framework=graph.targetFramework,
                              runtime_identifier=graph.runtimeIdentifier, graph_status=graph.status,
                              root=path[0], shortest_path=path, shortest_path_truncated=current is not None))
    return result, False


def _direction(before: str | None, after: str | None) -> str:
    if before is None:
        return "added"
    if after is None:
        return "removed"
    old, new = _version(before), _version(after)
    if old is None or new is None:
        return "same" if before == after else "unknown"
    return "upgrade" if new > old else "downgrade" if new < old else "same"


def _direct_changes(before: Snapshot, after: Snapshot) -> list[DirectChange]:
    old_graphs = {_graph_key(graph): graph for graph in before.graphs}
    new_graphs = {_graph_key(graph): graph for graph in after.graphs}
    changes = []
    for key in sorted(old_graphs.keys() & new_graphs.keys()):
        old, new = old_graphs[key], new_graphs[key]
        old_ids = {root.casefold() for root in old.roots}
        new_ids = {root.casefold() for root in new.roots}
        old_roots = {node.name.casefold(): node for node in old.nodes
                     if node.kind == "package" and node.id.casefold() in old_ids}
        new_roots = {node.name.casefold(): node for node in new.nodes
                     if node.kind == "package" and node.id.casefold() in new_ids}
        for name in sorted(old_roots.keys() | new_roots.keys()):
            prior, current = old_roots.get(name), new_roots.get(name)
            if (prior is not None and current is not None and
                (prior.version, prior.directConstraint, prior.versionManagement) ==
                    (current.version, current.directConstraint, current.versionManagement)):
                continue
            node = current or prior
            assert node is not None
            changes.append(DirectChange(
                project=old.project, target_framework=old.targetFramework, runtime_identifier=old.runtimeIdentifier,
                package_id=node.name, before_version=prior.version if prior else None,
                after_version=current.version if current else None, before_direct=prior is not None,
                after_direct=current is not None,
                direction=_direction(prior.version if prior else None, current.version if current else None),
            ))
    return changes


def _limited_changes(graphs: list[GraphComparison]) -> tuple[list[GraphComparison], bool]:
    changes = []
    remaining = _MAX_DIFF_ITEMS
    truncated = False
    for graph in graphs:
        if (not graph.nodes and not graph.edges and graph.before_status == graph.after_status and
            graph.before_warnings == graph.after_warnings):
            continue
        if remaining <= 0:
            truncated = True
            break
        nodes = graph.nodes[:remaining]
        remaining -= len(nodes)
        edges = graph.edges[:remaining]
        remaining -= len(edges)
        if len(nodes) != len(graph.nodes) or len(edges) != len(graph.edges):
            truncated = True
        before_warnings, before_truncated = _limit_messages(graph.before_warnings)
        after_warnings, after_truncated = _limit_messages(graph.after_warnings)
        truncated |= before_truncated or after_truncated
        changes.append(graph.model_copy(update={"nodes": nodes, "edges": edges,
                                                "before_warnings": before_warnings, "after_warnings": after_warnings}))
        remaining -= 1
    return changes, truncated


def _limit_messages(messages: list[str]) -> tuple[list[str], bool]:
    limited = [message[:_MAX_MESSAGE_CHARS] for message in messages[:_MAX_MESSAGES]]
    return limited, len(messages) > len(limited) or any(len(message) > _MAX_MESSAGE_CHARS for message in messages)


def _validate_snapshot_size(snapshot: Snapshot) -> None:
    for graph in snapshot.graphs:
        if (len(graph.project) > 4096 or len(graph.targetFramework) > 256 or
            len(graph.runtimeIdentifier or "") > 256):
            raise RemediationError("Snapshot contains an oversized project or target identifier.")
        for node in graph.nodes:
            if (len(node.id) > 1024 or len(node.name) > 256 or len(node.version) > 256 or
                len(node.projectPath or "") > 4096 or len(node.directConstraint or "") > 1024 or
                len(node.versionManagement or "") > 256):
                raise RemediationError("Snapshot contains an oversized graph node field.")
        if any(len(edge.source) > 1024 or len(edge.target) > 1024 or len(edge.constraint or "") > 1024
               for edge in graph.edges):
            raise RemediationError("Snapshot contains an oversized graph edge field.")


def _candidate(
    path: str, baseline: Snapshot, candidate: Snapshot, package_id: str,
    matches: dict[str, str], controls: list[Control], baseline_has_affected: bool,
) -> tuple[TestedCandidate, list[DirectChange]]:
    old = {_graph_key(graph): graph for graph in baseline.graphs}
    new = {_graph_key(graph): graph for graph in candidate.graphs}
    same_scope = baseline.scope == candidate.scope
    coverage_complete = (same_scope and baseline.coverage == "complete" and candidate.coverage == "complete")
    preserves = set(old).issubset(new) if coverage_complete else None
    findings = []
    for key in sorted(old.keys() | new.keys()):
        previous, current = old.get(key), new.get(key)
        if (previous is None or _package(previous, package_id) is None) and (
            current is None or _package(current, package_id) is None
        ):
            continue
        if current is None:
            assert previous is not None
            findings.append(TargetFinding(project=previous.project, target_framework=previous.targetFramework,
                                          runtime_identifier=previous.runtimeIdentifier, version=None, status="unknown"))
        else:
            findings.append(_finding(current, package_id, matches,
                                     absent_known=coverage_complete and current.status == "complete"))
    statuses = {finding.status for finding in findings}
    if candidate.restoreStatus == "failed":
        outcome = "restore_failed"
    elif "affected" in statuses:
        outcome = "still_affected"
    elif not baseline_has_affected or not coverage_complete or preserves is not True or "unknown" in statuses:
        outcome = "unknown"
    elif all(_package(graph, package_id) is None for graph in candidate.graphs):
        outcome = "removes_package"
    else:
        outcome = "outside_affected_range"

    comparison = compare_snapshots(baseline, candidate)
    package_changes = set()
    for graph in comparison.graphs:
        for change in graph.nodes:
            node = change.after or change.before
            if node and node.kind == "package" and (
                change.before is None or change.after is None or change.before.version != change.after.version
            ):
                package_changes.add(node.name.casefold())
    direct_changes = _direct_changes(baseline, candidate) if same_scope else []
    override = False
    direct_target_changes = []
    for change in direct_changes:
        if change.package_id.casefold() != package_id.casefold():
            continue
        graph = old.get((change.project, change.target_framework.casefold(), (change.runtime_identifier or "").casefold()))
        if not change.before_direct and change.after_direct and graph is not None and _package(graph, package_id):
            override = True
        elif change.before_direct and change.after_direct and change.before_version != change.after_version:
            direct_target_changes.append(change)
    direct_change = bool(direct_target_changes)
    direct_upgrade = direct_change and all(change.direction == "upgrade" for change in direct_target_changes)
    parent_keys = {(control.project, control.target_framework.casefold(), (control.runtime_identifier or "").casefold(),
                    control.root.name.casefold()) for control in controls
                   if control.root.kind == "package" and control.root.name.casefold() != package_id.casefold()}
    parent_changes = [change for change in direct_changes
                      if (change.project, change.target_framework.casefold(), (change.runtime_identifier or "").casefold(),
                          change.package_id.casefold()) in parent_keys and change.before_direct and change.after_direct and
                      change.before_version != change.after_version]
    parent_upgrade = bool(parent_changes) and all(change.direction == "upgrade" for change in parent_changes)
    kind = ("combined" if sum((override, direct_change, bool(parent_changes))) > 1 else
            "direct-override" if override else "direct-upgrade" if direct_upgrade else
            "direct-change" if direct_change else "parent-upgrade" if parent_upgrade else
            "parent-change" if parent_changes else "other")
    graph_changes, changes_truncated = _limited_changes(comparison.graphs)
    notes = []
    if not same_scope:
        notes.append("Snapshot scopes differ.")
    if not coverage_complete:
        notes.append("Incomplete coverage prevents a solution-wide resolution claim.")
    if preserves is False:
        notes.append("One or more baseline project targets are missing.")
    if not baseline_has_affected:
        notes.append("The selected advisory was not observed as affected in the baseline.")
    if changes_truncated or len(direct_changes) > _MAX_DIFF_ITEMS:
        notes.append("Change details were truncated.")
    if len(findings) > _MAX_FINDINGS:
        notes.append("Target findings were truncated.")
    warnings, warnings_truncated = _limit_messages(candidate.restoreWarnings)
    new_warnings, new_warnings_truncated = _limit_messages(comparison.restore_warnings_added)
    diagnostics, diagnostics_truncated = _limit_messages([item.message for item in candidate.diagnostics])
    messages_truncated = warnings_truncated or new_warnings_truncated or diagnostics_truncated
    if messages_truncated:
        notes.append("Restore warnings or diagnostics were truncated.")
    return TestedCandidate(
        snapshot_path=path, outcome=outcome, kind=kind, restore_status=candidate.restoreStatus,
        restore_exit_code=candidate.restoreExitCode, restore_warnings=warnings,
        new_restore_warnings=new_warnings, diagnostics=diagnostics, messages_truncated=messages_truncated,
        preserves_targets=preserves,
        changed_package_count=len(package_changes), direct_changes=direct_changes[:_MAX_DIFF_ITEMS],
        direct_changes_truncated=len(direct_changes) > _MAX_DIFF_ITEMS, target_findings=findings[:_MAX_FINDINGS],
        target_findings_truncated=len(findings) > _MAX_FINDINGS,
        graph_changes=graph_changes, graph_changes_truncated=changes_truncated, notes=notes,
    ), direct_changes


def find_remediating_parent_versions(
    root: Path, baseline_path: str, package_id: str, advisory_id: str,
    candidate_paths: list[str], package_cache_directory: str | None = None,
) -> RemediationResult:
    if not valid_package_id(package_id):
        raise RemediationError("Enter a valid NuGet package ID.")
    if not advisory_id.strip() or len(advisory_id) > 200:
        raise RemediationError("Enter an advisory ID or alias of at most 200 characters.")
    if len(candidate_paths) > _MAX_CANDIDATES or len(set(candidate_paths)) != len(candidate_paths):
        raise RemediationError(f"Provide at most {_MAX_CANDIDATES} distinct candidate snapshot paths.")
    if not candidate_paths and package_cache_directory is None:
        raise RemediationError("Provide candidate snapshots, a local package cache, or both.")
    baseline = _load(root, baseline_path)
    if baseline.restoreStatus != "success":
        raise RemediationError("The baseline snapshot must have a successful restore.")
    snapshots = [(path, _load(root, path)) for path in candidate_paths]
    for snapshot in [baseline, *(item[1] for item in snapshots)]:
        _validate_snapshot_size(snapshot)
    baseline_nodes = [_package(graph, package_id) for graph in baseline.graphs]
    if not any(node is not None for node in baseline_nodes):
        raise RemediationError("The baseline does not contain the requested package.")
    versions = sorted({node.version for snapshot in [baseline, *(item[1] for item in snapshots)]
                       for graph in snapshot.graphs if (node := _package(graph, package_id)) is not None})
    supported = [version for version in versions if _version(version) is not None]
    if not supported:
        raise RemediationError("No recorded package versions are supported by the local advisory matcher.")
    lookups = lookup_advisories_batch(root, package_id, supported)
    matches = {}
    found = False
    truncated = False
    for version, lookup in lookups.items():
        relevant = [item for item in lookup.advisories
                    if advisory_id.casefold() in {item.id.casefold(), *(alias.casefold() for alias in item.aliases)}]
        if len(relevant) > 1:
            raise RemediationError("The advisory ID matches multiple local records.")
        if relevant:
            found = True
            matches[version] = relevant[0].version_match
        else:
            matches[version] = "unknown"
        truncated |= lookup.truncated
    if not found and not truncated:
        raise RemediationError("The selected advisory was not found for this package in the local dataset.")
    findings = [_finding(graph, package_id, matches) for graph in baseline.graphs
                if _package(graph, package_id) is not None]
    affected = any(finding.status == "affected" for finding in findings)
    controls = []
    controls_truncated = False
    unresolved_control_graphs = 0
    for graph in baseline.graphs:
        node = _package(graph, package_id)
        if node is not None and matches.get(node.version, "unknown") != "not_matched":
            found_controls, truncated_controls = _controls(graph, package_id, _MAX_CONTROLS - len(controls))
            controls.extend(found_controls)
            controls_truncated |= truncated_controls
            if not found_controls and not truncated_controls:
                unresolved_control_graphs += 1
    candidate_pairs = [_candidate(path, baseline, snapshot, package_id, matches, controls, affected)
                       for path, snapshot in snapshots]
    outcome_order = {"removes_package": 0, "outside_affected_range": 1,
                     "unknown": 2, "still_affected": 3, "restore_failed": 4}
    candidate_pairs.sort(key=lambda pair: (
        outcome_order[pair[0].outcome], pair[0].preserves_targets is not True,
        pair[0].kind in ("direct-override", "combined"), pair[0].changed_package_count,
        pair[0].snapshot_path,
    ))
    lowest: dict[str, tuple[tuple, str, str, list[str]]] = {}
    for result, changes in candidate_pairs:
        parent_changes = [change for change in changes if change.package_id.casefold() != package_id.casefold()]
        distinct = {change.package_id.casefold() for change in parent_changes}
        changed_names = {change.package_id.casefold() for change in changes}
        if (controls_truncated or result.outcome not in ("removes_package", "outside_affected_range") or
            result.kind != "parent-upgrade" or len(distinct) != 1 or len(changed_names) != 1):
            continue
        new_versions = {change.after_version for change in parent_changes}
        if len(new_versions) != 1 or None in new_versions:
            continue
        value = next(iter(new_versions))
        assert value is not None
        parsed = _version(value)
        if parsed is None:
            continue
        name = parent_changes[0].package_id
        key = name.casefold()
        if key not in lowest or parsed < lowest[key][0]:
            lowest[key] = (parsed, name, value, [result.snapshot_path])
        elif parsed == lowest[key][0]:
            lowest[key][3].append(result.snapshot_path)
    lowest_tested = [LowestTested(parent_package=name, version=version, snapshot_paths=paths)
                     for _, name, version, paths in sorted(lowest.values(), key=lambda item: item[1].casefold())]

    cache_packages = []
    cache_truncated = False
    cache_path = None
    if package_cache_directory is not None:
        cache = resolve_cache(root, package_cache_directory)
        if not read_privacy_settings(root)["externalNugetCacheEnabled"] and not cache.is_relative_to(root.resolve()):
            raise CacheError("External NuGet cache access is disabled in Privacy & sources.")
        cache_path = str(cache)
        names = {control.root.name.casefold(): control.root.name for control in controls if control.root.kind == "package"}
        names.pop(package_id.casefold(), None)
        selected = [package_id] + [names[name] for name in sorted(names)]
        cache_truncated = controls_truncated or len(selected) > _MAX_CACHE_PACKAGES
        for name in selected[:_MAX_CACHE_PACKAGES]:
            cache_packages.append(inspect_cached_package(cache, name))
    lookup = next(iter(lookups.values()))
    limitations = [
        "Only supplied snapshots were tested; cached versions and Nuspec dependency groups are unverified metadata.",
        "A result applies only to the selected advisory, not other advisories, compatibility, builds, tests, or deployment.",
        "Incomplete or stale snapshots, missing graphs, and external projects limit conclusions.",
        "Recorded roots can be implicit; inferred parent and override labels do not prove which reference was edited.",
        "Local OSV and cache data are untrusted; dataset file time does not establish advisory freshness.",
    ]
    if len(supported) != len(versions):
        limitations.append("Some package versions are unsupported by the advisory matcher and remain unknown.")
    if truncated:
        limitations.append("Advisory lookup was truncated; missing matches remain unknown.")
    if controls_truncated:
        limitations.append("Controlling-reference details were truncated.")
    if unresolved_control_graphs:
        limitations.append(f"No path to a recorded controlling root was found in {unresolved_control_graphs} target graph(s).")
    if len(findings) > _MAX_FINDINGS:
        limitations.append("Baseline target findings were truncated.")
    if any(control.shortest_path_truncated for control in controls):
        limitations.append("Some controlling paths were truncated.")
    return RemediationResult(
        package_id=package_id, advisory_id=advisory_id, baseline_path=baseline_path,
        advisory_source=lookup.source, dataset_updated_at=lookup.dataset_updated_at,
        baseline_coverage=baseline.coverage, baseline_findings=findings[:_MAX_FINDINGS],
        baseline_findings_truncated=len(findings) > _MAX_FINDINGS,
        controls=controls, controls_truncated=controls_truncated,
        candidates=[result for result, _ in candidate_pairs], lowest_tested_parent_versions=lowest_tested,
        cache_directory=cache_path, cache_packages=cache_packages, cache_packages_truncated=cache_truncated,
        limitations=limitations,
    )
