from pathlib import Path
from typing import Literal

from pydantic import BaseModel, ConfigDict, ValidationError, model_validator

_MAX_SNAPSHOT_BYTES = 32 * 1024 * 1024


class ResolutionError(Exception):
    pass


class SnapshotModel(BaseModel):
    model_config = ConfigDict(extra="forbid", strict=True)


class Diagnostic(SnapshotModel):
    severity: str
    message: str
    projectId: str | None
    producerId: str | None


class Node(SnapshotModel):
    id: str
    kind: Literal["package", "project"]
    name: str
    version: str
    projectPath: str | None
    projectAnalysis: Literal["analyzed", "outside-repository", "not-analyzed", "unknown"] | None
    directConstraint: str | None
    versionManagement: Literal["central", "unknown"] | None


class Edge(SnapshotModel):
    source: str
    target: str
    constraint: str | None


class ProjectReference(SnapshotModel):
    sourceProject: str
    targetProject: str | None
    targetName: str | None
    analysis: Literal["analyzed", "outside-repository", "not-analyzed", "unknown"]


class Graph(SnapshotModel):
    project: str
    targetFramework: str
    runtimeIdentifier: str | None
    status: Literal["complete", "partial"]
    nodes: list[Node]
    roots: list[str]
    edges: list[Edge]
    warnings: list[str]

    @model_validator(mode="after")
    def validate_graph(self):
        ids = [node.id.casefold() for node in self.nodes]
        identities = [_identity(node) for node in self.nodes]
        if len(set(ids)) != len(ids) or len(set(identities)) != len(identities):
            raise ValueError("Graph contains duplicate nodes.")
        if len({root.casefold() for root in self.roots}) != len(self.roots):
            raise ValueError("Graph contains duplicate roots.")
        known = set(ids)
        if any(root.casefold() not in known for root in self.roots):
            raise ValueError("Graph contains an unknown root.")
        edges = [(edge.source.casefold(), edge.target.casefold()) for edge in self.edges]
        if len(set(edges)) != len(edges) or any(source not in known or target not in known for source, target in edges):
            raise ValueError("Graph contains duplicate or unknown edges.")
        return self


class Snapshot(SnapshotModel):
    schemaVersion: Literal[1]
    analyzedAt: str
    scope: str
    coverage: Literal["complete", "partial", "unavailable"]
    restoreStatus: Literal["success", "failed"]
    restoreExitCode: int
    restoreWarnings: list[str]
    diagnostics: list[Diagnostic]
    projectReferences: list[ProjectReference]
    graphs: list[Graph]

    @model_validator(mode="after")
    def validate_graphs(self):
        keys = [_graph_key(graph) for graph in self.graphs]
        if len(set(keys)) != len(keys):
            raise ValueError("Snapshot contains duplicate project targets.")
        if self.coverage == "unavailable" and self.graphs:
            raise ValueError("Unavailable coverage cannot contain graphs.")
        if self.restoreStatus == "failed" and (self.coverage != "unavailable" or self.graphs):
            raise ValueError("Failed restores cannot provide resolution graphs.")
        if (self.restoreStatus == "success") != (self.restoreExitCode == 0):
            raise ValueError("Restore status does not match the exit code.")
        if self.coverage == "complete" and (
            any(graph.status != "complete" for graph in self.graphs) or
            any(reference.analysis != "analyzed" for reference in self.projectReferences)
        ):
            raise ValueError("Complete coverage cannot contain partial graphs or unanalyzed references.")
        return self


class ComparedSnapshot(BaseModel):
    scope: str
    analyzed_at: str
    coverage: Literal["complete", "partial", "unavailable"]
    restore_status: Literal["success", "failed"]
    restore_exit_code: int
    restore_warnings: list[str]
    diagnostics: list[Diagnostic]
    project_references: list[ProjectReference]


class ComparedNode(BaseModel):
    kind: Literal["package", "project"]
    name: str
    version: str
    project_path: str | None
    project_analysis: str | None
    direct: bool
    direct_constraint: str | None
    version_management: str | None


class NodeChange(BaseModel):
    change: Literal["added", "removed", "changed"]
    before: ComparedNode | None
    after: ComparedNode | None


class EdgeEndpoint(BaseModel):
    kind: Literal["package", "project"]
    name: str


class EdgeChange(BaseModel):
    change: Literal["added", "removed", "changed"]
    source: EdgeEndpoint
    target: EdgeEndpoint
    before_constraint: str | None
    after_constraint: str | None


class GraphComparison(BaseModel):
    project: str
    target_framework: str
    runtime_identifier: str | None
    before_status: Literal["complete", "partial", "absent", "unknown"]
    after_status: Literal["complete", "partial", "absent", "unknown"]
    comparison: Literal["complete", "partial", "unavailable"]
    before_warnings: list[str]
    after_warnings: list[str]
    nodes: list[NodeChange]
    edges: list[EdgeChange]


class ComparisonResult(BaseModel):
    before: ComparedSnapshot
    after: ComparedSnapshot
    restore_warnings_added: list[str]
    restore_warnings_removed: list[str]
    limitations: list[str]
    graphs: list[GraphComparison]


def _identity(node: Node) -> tuple[str, str]:
    if node.kind == "project" and node.projectPath:
        return node.kind, node.projectPath
    return node.kind, node.name.casefold()


def _graph_key(graph: Graph) -> tuple[str, str, str]:
    return graph.project, graph.targetFramework.casefold(), (graph.runtimeIdentifier or "").casefold()


def _load(root: Path, path: str) -> Snapshot:
    if not path.strip():
        raise ResolutionError("Snapshot path must not be empty.")
    try:
        resolved = (root / path).resolve(strict=True)
        if not resolved.is_relative_to(root) or not resolved.is_file():
            raise ResolutionError("Snapshot must be a file inside the configured repository.")
        with resolved.open("rb") as stream:
            data = stream.read(_MAX_SNAPSHOT_BYTES + 1)
        if len(data) > _MAX_SNAPSHOT_BYTES:
            raise ResolutionError("Snapshot exceeds the 32 MiB limit.")
        return Snapshot.model_validate_json(data)
    except (OSError, ValueError, RuntimeError, ValidationError) as error:
        raise ResolutionError(f"Cannot read a valid resolution snapshot: {error}") from error


def _node_value(node: Node, roots: set[str]) -> dict:
    return {
        "kind": node.kind, "name": node.name, "version": node.version,
        "project_path": node.projectPath, "project_analysis": node.projectAnalysis,
        "direct": node.id.casefold() in roots, "direct_constraint": node.directConstraint,
        "version_management": node.versionManagement,
    }


def _edges(graph: Graph) -> dict[tuple[tuple[str, str], tuple[str, str]], str | None]:
    ids = {node.id.casefold(): _identity(node) for node in graph.nodes}
    return {(ids[edge.source.casefold()], ids[edge.target.casefold()]): edge.constraint for edge in graph.edges}


def _compare_graph(before: Graph | None, after: Graph | None, before_coverage: str, after_coverage: str) -> dict:
    graph = after or before
    assert graph is not None
    missing_unknown = (before is None and before_coverage != "complete") or (
        after is None and after_coverage != "complete")
    old_nodes = {_identity(node): node for node in before.nodes} if before else {}
    new_nodes = {_identity(node): node for node in after.nodes} if after else {}
    old_roots = {root.casefold() for root in before.roots} if before else set()
    new_roots = {root.casefold() for root in after.roots} if after else set()
    nodes = []
    for key in sorted(old_nodes.keys() | new_nodes.keys()) if not missing_unknown else []:
        old = _node_value(old_nodes[key], old_roots) if key in old_nodes else None
        new = _node_value(new_nodes[key], new_roots) if key in new_nodes else None
        if old != new:
            nodes.append({"change": "added" if old is None else "removed" if new is None else "changed",
                          "before": old, "after": new})
    old_edges = _edges(before) if before else {}
    new_edges = _edges(after) if after else {}
    edges = []
    for key in sorted(old_edges.keys() | new_edges.keys()) if not missing_unknown else []:
        if key not in old_edges or key not in new_edges or old_edges[key] != new_edges[key]:
            edges.append({
                "change": "added" if key not in old_edges else "removed" if key not in new_edges else "changed",
                "source": {"kind": key[0][0], "name": key[0][1]},
                "target": {"kind": key[1][0], "name": key[1][1]},
                "before_constraint": old_edges.get(key), "after_constraint": new_edges.get(key),
            })
    return {
        "project": graph.project, "target_framework": graph.targetFramework,
        "runtime_identifier": graph.runtimeIdentifier,
        "before_status": before.status if before else "absent" if before_coverage == "complete" else "unknown",
        "after_status": after.status if after else "absent" if after_coverage == "complete" else "unknown",
        "comparison": "unavailable" if missing_unknown else "partial" if (
            before_coverage != "complete" or after_coverage != "complete" or
            (before and before.status != "complete") or (after and after.status != "complete")) else "complete",
        "before_warnings": before.warnings if before else [],
        "after_warnings": after.warnings if after else [],
        "nodes": nodes, "edges": edges,
    }


def compare_snapshots(before: Snapshot, after: Snapshot) -> ComparisonResult:
    old = {_graph_key(graph): graph for graph in before.graphs}
    new = {_graph_key(graph): graph for graph in after.graphs}
    scopes_differ = before.scope != after.scope
    return ComparisonResult(
        before={"scope": before.scope, "analyzed_at": before.analyzedAt, "coverage": before.coverage,
                   "restore_status": before.restoreStatus, "restore_warnings": before.restoreWarnings,
                   "restore_exit_code": before.restoreExitCode,
                   "diagnostics": [item.model_dump() for item in before.diagnostics],
                   "project_references": [item.model_dump() for item in before.projectReferences]},
        after={"scope": after.scope, "analyzed_at": after.analyzedAt, "coverage": after.coverage,
                  "restore_status": after.restoreStatus, "restore_warnings": after.restoreWarnings,
                  "restore_exit_code": after.restoreExitCode,
                  "diagnostics": [item.model_dump() for item in after.diagnostics],
                  "project_references": [item.model_dump() for item in after.projectReferences]},
        restore_warnings_added=sorted(set(after.restoreWarnings) - set(before.restoreWarnings)),
        restore_warnings_removed=sorted(set(before.restoreWarnings) - set(after.restoreWarnings)),
        limitations=[
            "Changes describe recorded graphs only; partial or absent coverage is not proof of addition or removal.",
            "Effective constraints do not necessarily identify the file or mechanism controlling a version.",
        ] + (["Snapshot scopes differ; review whether their graphs are comparable."] if scopes_differ else []),
        graphs=[_compare_graph(old.get(key), new.get(key),
                               "partial" if scopes_differ else before.coverage,
                               "partial" if scopes_differ else after.coverage)
                for key in sorted(old.keys() | new.keys())],
    )


def compare_dependency_resolutions(root: Path, before_path: str, after_path: str) -> ComparisonResult:
    return compare_snapshots(_load(root, before_path), _load(root, after_path))
