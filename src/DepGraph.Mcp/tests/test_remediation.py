import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from mcp import Client

from depgraph_mcp.nuget_cache import CacheError
from depgraph_mcp.remediation import RemediationError, find_remediating_parent_versions
from depgraph_mcp.server import create_server


def node(name, version):
    return {
        "id": f"{name}/{version}", "kind": "package", "name": name, "version": version,
        "projectPath": None, "projectAnalysis": None, "directConstraint": None, "versionManagement": None,
    }


def graph(parent_version, child_version, *, override=False, tfm="net10.0", status="complete"):
    parent = node("Example.Parent", parent_version)
    child = node("Example.Child", child_version) if child_version else None
    return {
        "project": "App.csproj", "targetFramework": tfm, "runtimeIdentifier": None, "status": status,
        "nodes": [parent] + ([child] if child else []),
        "roots": [parent["id"]] + ([child["id"]] if override and child else []),
        "edges": [{"source": parent["id"], "target": child["id"], "constraint": "[1.0, )"}] if child else [],
        "warnings": ["incomplete"] if status == "partial" else [],
    }


def snapshot(graphs, *, coverage="complete", failed=False):
    return {
        "schemaVersion": 1, "analyzedAt": "2026-01-01T00:00:00Z", "scope": "App.sln",
        "coverage": "unavailable" if failed else coverage, "restoreStatus": "failed" if failed else "success",
        "restoreExitCode": 1 if failed else 0, "restoreWarnings": ["NU1605"] if failed else [],
        "diagnostics": [{"severity": "error", "message": "restore conflict", "projectId": None,
                         "producerId": "nuget-assets"}] if failed else [],
        "projectReferences": [], "graphs": [] if failed else graphs,
    }


class RemediationTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name).resolve()
        osv = self.root / ".depgraph/osv"
        osv.mkdir(parents=True)
        with ZipFile(osv / "nuget.zip", "w") as archive:
            archive.writestr("advisory.json", json.dumps({
                "id": "OSV-1", "aliases": ["GHSA-example"],
                "affected": [{"package": {"ecosystem": "NuGet", "name": "Example.Child"},
                              "ranges": [{"type": "ECOSYSTEM",
                                          "events": [{"introduced": "0"}, {"fixed": "2.0.0"}]}]}],
            }))

    async def asyncTearDown(self):
        self.temp.cleanup()

    def write(self, name, data):
        (self.root / name).write_text(json.dumps(data))

    def cache_version(self, package, version, dependency):
        directory = self.root / "cache" / package.lower() / version
        directory.mkdir(parents=True)
        (directory / f"{package.lower()}.nuspec").write_text(
            '<?xml version="1.0" encoding="utf-8"?><package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
            f'<metadata><id>{package}</id><version>{version}</version><dependencies>'
            f'<group targetFramework="net10.0"><dependency id="Example.Child" version="{dependency}" />'
            '</group></dependencies></metadata></package>')

    async def test_ranks_tested_candidates_and_reports_unverified_cache_metadata(self):
        self.write("baseline.json", snapshot([graph("1.0.0", "1.0.0")]))
        self.write("removed.json", snapshot([graph("2.0.0", None)]))
        self.write("ineffective.json", snapshot([graph("1.1.0", "1.0.0")]))
        self.write("override.json", snapshot([graph("1.0.0", "2.0.0", override=True)]))
        self.write("parent-fixed.json", snapshot([graph("3.0.0", "2.0.0")]))
        self.write("failed.json", snapshot([], failed=True))
        for version in ("1.0.0", "2.0.0", "3.0.0", "4.0.0"):
            self.cache_version("Example.Parent", version, "[2.0.0, )")
        paths = ["ineffective.json", "failed.json", "override.json", "parent-fixed.json", "removed.json"]
        with patch("socket.socket", side_effect=AssertionError("network used")), \
             patch("subprocess.Popen", side_effect=AssertionError("command executed")):
            result = find_remediating_parent_versions(
                self.root, "baseline.json", "Example.Child", "GHSA-example", paths, "cache")
        self.assertEqual(result.baseline_findings[0].status, "affected")
        self.assertEqual([item.root.name for item in result.controls], ["Example.Parent"])
        self.assertEqual([item.name for item in result.controls[0].shortest_path],
                         ["Example.Parent", "Example.Child"])
        self.assertEqual([item.outcome for item in result.candidates],
                         ["removes_package", "outside_affected_range", "outside_affected_range",
                          "still_affected", "restore_failed"])
        candidates = {item.snapshot_path: item for item in result.candidates}
        self.assertEqual(candidates["removed.json"].kind, "parent-upgrade")
        self.assertTrue(candidates["removed.json"].preserves_targets)
        self.assertTrue(candidates["removed.json"].graph_changes)
        self.assertEqual(candidates["override.json"].kind, "direct-override")
        self.assertEqual(candidates["failed.json"].new_restore_warnings, ["NU1605"])
        self.assertIn("restore conflict", candidates["failed.json"].diagnostics)
        self.assertEqual(result.lowest_tested_parent_versions[0].version, "2.0.0")
        cached = next(item for item in result.cache_packages if item.package_id == "Example.Parent")
        self.assertEqual([item.version for item in cached.versions], ["1.0.0", "2.0.0", "3.0.0", "4.0.0"])
        self.assertEqual(cached.versions[-1].dependencies[0].constraint, "[2.0.0, )")
        self.assertIn("unverified metadata", result.limitations[0])
        async with Client(create_server(self.root)) as client:
            response = await client.call_tool("find_remediating_parent_versions", {
                "baseline_path": "baseline.json", "package_id": "Example.Child", "advisory_id": "GHSA-example",
                "candidate_paths": paths,
            })
            self.assertFalse(response.is_error, response.content)
            self.assertEqual(response.structured_content["candidates"][0]["outcome"], "removes_package")

    async def test_incomplete_or_missing_targets_do_not_prove_a_fix(self):
        self.write("baseline.json", snapshot([graph("1.0.0", "1.0.0"),
                                               graph("1.0.0", "1.0.0", tfm="net8.0")]))
        self.write("dropped.json", snapshot([graph("2.0.0", None)]))
        self.write("partial.json", snapshot([graph("2.0.0", "2.0.0", status="partial")], coverage="partial"))
        result = find_remediating_parent_versions(
            self.root, "baseline.json", "Example.Child", "OSV-1", ["dropped.json", "partial.json"])
        candidates = {item.snapshot_path: item for item in result.candidates}
        self.assertEqual(candidates["dropped.json"].outcome, "unknown")
        self.assertFalse(candidates["dropped.json"].preserves_targets)
        self.assertEqual(candidates["partial.json"].outcome, "unknown")
        self.assertIsNone(candidates["partial.json"].preserves_targets)
        self.assertFalse(result.lowest_tested_parent_versions)

    async def test_downgrade_is_not_labelled_as_an_upgrade(self):
        self.write("baseline.json", snapshot([graph("2.0.0", "1.0.0")]))
        self.write("downgrade.json", snapshot([graph("1.0.0", None)]))
        result = find_remediating_parent_versions(
            self.root, "baseline.json", "Example.Child", "OSV-1", ["downgrade.json"])
        self.assertEqual(result.candidates[0].kind, "parent-change")
        self.assertEqual(result.candidates[0].direct_changes[0].direction, "downgrade")
        self.assertEqual(result.lowest_tested_parent_versions, [])

    async def test_warning_only_graph_changes_and_truncated_restore_messages_are_visible(self):
        baseline = graph("1.0.0", "1.0.0")
        candidate = graph("1.0.0", "1.0.0")
        candidate["warnings"] = ["graph warning"]
        candidate_snapshot = snapshot([candidate])
        candidate_snapshot["restoreWarnings"] = [f"warning {index}" for index in range(51)]
        self.write("baseline.json", snapshot([baseline]))
        self.write("candidate.json", candidate_snapshot)
        result = find_remediating_parent_versions(
            self.root, "baseline.json", "Example.Child", "OSV-1", ["candidate.json"])
        change = result.candidates[0]
        self.assertEqual(change.graph_changes[0].after_warnings, ["graph warning"])
        self.assertTrue(change.messages_truncated)
        self.assertEqual(len(change.restore_warnings), 50)

    async def test_cache_prioritizes_selected_package_when_controls_are_truncated(self):
        baseline = graph("1.0.0", "1.0.0")
        for index in range(10):
            root = node(f"Example.A{index}", "1.0.0")
            baseline["nodes"].append(root)
            baseline["roots"].append(root["id"])
            baseline["edges"].append({"source": root["id"], "target": "Example.Child/1.0.0", "constraint": None})
        self.write("baseline.json", snapshot([baseline]))
        (self.root / "cache").mkdir()
        result = find_remediating_parent_versions(
            self.root, "baseline.json", "Example.Child", "OSV-1", [], "cache")
        self.assertTrue(result.cache_packages_truncated)
        self.assertEqual(result.cache_packages[0].package_id, "Example.Child")

    async def test_multiple_controlling_roots_and_disconnected_package_are_explicit(self):
        baseline = graph("1.0.0", "1.0.0")
        second = node("Example.Other", "1.0.0")
        baseline["nodes"].append(second)
        baseline["roots"].append(second["id"])
        baseline["edges"].append({"source": second["id"], "target": "Example.Child/1.0.0", "constraint": "[1.0]"})
        baseline["edges"].append({"source": "Example.Child/1.0.0", "target": second["id"], "constraint": None})
        disconnected = graph("1.0.0", "1.0.0", tfm="net8.0")
        disconnected["edges"] = []
        self.write("baseline.json", snapshot([baseline, disconnected]))
        self.write("candidate.json", snapshot([graph("2.0.0", None)]))
        result = find_remediating_parent_versions(
            self.root, "baseline.json", "Example.Child", "OSV-1", ["candidate.json"])
        self.assertEqual({control.root.name for control in result.controls}, {"Example.Parent", "Example.Other"})
        self.assertTrue(any("No path" in item for item in result.limitations))
        self.assertEqual(result.candidates[0].outcome, "unknown")

    async def test_missing_advisory_invalid_cache_and_unsupported_ranges_are_explicit(self):
        self.write("baseline.json", snapshot([graph("1.0.0", "1.0.0")]))
        self.write("candidate.json", snapshot([graph("2.0.0", "2.0.0")]))
        with self.assertRaises(RemediationError):
            find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "missing", ["candidate.json"])
        with self.assertRaises(CacheError):
            find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], "missing")
        osv = self.root / ".depgraph/osv/nuget.zip"
        with ZipFile(osv, "w") as archive:
            archive.writestr("unknown.json", json.dumps({
                "id": "OSV-1",
                "affected": [{"package": {"ecosystem": "NuGet", "name": "Example.Child"},
                              "ranges": [{"type": "GIT", "events": [{"introduced": "0"}]}]}],
            }))
        result = find_remediating_parent_versions(self.root, "baseline.json", "Example.Child",
                                                  "OSV-1", ["candidate.json"])
        self.assertEqual(result.baseline_findings[0].status, "unknown")
        self.assertEqual(result.candidates[0].outcome, "unknown")

    async def test_cache_nuspec_failures_and_symlink_escape_are_reported(self):
        self.write("baseline.json", snapshot([graph("1.0.0", "1.0.0")]))
        self.cache_version("Example.Parent", "2.0.0", "[2.0.0]")
        spec = self.root / "cache/example.parent/2.0.0/example.parent.nuspec"
        spec.write_text('<!DOCTYPE package [<!ENTITY x "x">]><package>&x;</package>')
        result = find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], "cache")
        parent = next(item for item in result.cache_packages if item.package_id == "Example.Parent")
        self.assertIn("document type", parent.versions[0].error)
        with tempfile.TemporaryDirectory() as external:
            (self.root / "cache/example.child").symlink_to(external, target_is_directory=True)
            with self.assertRaises(CacheError):
                find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], "cache")

    async def test_external_cache_can_be_disabled_including_symlinked_paths(self):
        self.write("baseline.json", snapshot([graph("1.0.0", "1.0.0")]))
        settings = self.root / ".depgraph/privacy.json"
        settings.write_text(json.dumps({"osvLookupEnabled": True, "osvDownloadEnabled": False,
                                        "externalNugetCacheEnabled": False}))
        (self.root / "cache").mkdir()
        inside = find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], "cache")
        self.assertEqual(inside.cache_directory, str(self.root / "cache"))
        with tempfile.TemporaryDirectory() as external:
            (self.root / "external-link").symlink_to(external, target_is_directory=True)
            for path in (external, "external-link"):
                with self.subTest(path=path):
                    with self.assertRaisesRegex(CacheError, "External NuGet cache access is disabled"):
                        find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], path)
            async with Client(create_server(self.root)) as client:
                response = await client.call_tool("find_remediating_parent_versions", {
                    "baseline_path": "baseline.json", "package_id": "Example.Child", "advisory_id": "OSV-1",
                    "package_cache_directory": external,
                })
                self.assertTrue(response.is_error)
                self.assertIn("External NuGet cache access is disabled", response.content[0].text)
            settings.write_text(json.dumps({"osvLookupEnabled": True, "osvDownloadEnabled": False,
                                            "externalNugetCacheEnabled": True}))
            allowed = find_remediating_parent_versions(self.root, "baseline.json", "Example.Child", "OSV-1", [], external)
            self.assertEqual(allowed.cache_directory, str(Path(external).resolve()))


if __name__ == "__main__":
    unittest.main()
