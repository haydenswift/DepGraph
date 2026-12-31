import asyncio
import json
import os
from pathlib import Path
import shutil
import tempfile
import unittest
from zipfile import ZipFile

from mcp import Client

from depgraph_mcp.resolutions import ResolutionError, compare_dependency_resolutions
from depgraph_mcp.server import create_server

_CLI = Path(__file__).resolve().parents[3] / "src/DepGraph.Cli/bin/Debug/net10.0/DepGraph.Cli.dll"


def node(name, version, constraint=None, management=None):
    return {
        "id": f"{name}/{version}", "kind": "package", "name": name, "version": version,
        "projectPath": None, "projectAnalysis": None, "directConstraint": constraint,
        "versionManagement": management,
    }


def graph(target, parent, child, status="complete", rid=None):
    return {
        "project": "App.csproj", "targetFramework": target, "runtimeIdentifier": rid,
        "status": status, "nodes": [parent, child], "roots": [parent["id"]],
        "edges": [{"source": parent["id"], "target": child["id"], "constraint": "[1.0]"}],
        "warnings": ["Unresolved dependency"] if status == "partial" else [],
    }


def snapshot(graphs, coverage="complete"):
    return {
        "schemaVersion": 1, "analyzedAt": "2026-01-01T00:00:00Z", "scope": "App.sln",
        "coverage": coverage, "restoreStatus": "success", "restoreExitCode": 0, "restoreWarnings": [],
        "diagnostics": [], "projectReferences": [], "graphs": graphs,
    }


class ResolutionTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name).resolve()

    async def asyncTearDown(self):
        self.temp.cleanup()

    def write(self, name, data):
        (self.root / name).write_text(json.dumps(data))

    async def test_compares_versions_edges_constraints_and_target_coverage(self):
        old = snapshot([
            graph("net8.0", node("Parent", "1.0", "[1.0, )", "central"), node("Child", "1.0")),
            graph("net10.0", node("Parent", "1.0"), node("Child", "1.0"), rid="linux-x64"),
        ])
        new_graph = graph("net8.0", node("Parent", "2.0", "[2.0, )", "central"), node("Other", "1.0"), "partial")
        new_graph["edges"][0]["constraint"] = "[2.0]"
        new = snapshot([new_graph, graph("net10.0", node("Parent", "1.0"), node("Child", "1.0"),
                                         rid="linux-x64")], "partial")
        new["restoreWarnings"] = ["NU1605"]
        self.write("before.json", old)
        self.write("after.json", new)
        result = compare_dependency_resolutions(self.root, "before.json", "after.json").model_dump()
        self.assertEqual(result["after"]["restore_warnings"], ["NU1605"])
        self.assertEqual(result["restore_warnings_added"], ["NU1605"])
        self.assertEqual(result["after"]["coverage"], "partial")
        changed = next(item for item in result["graphs"] if item["target_framework"] == "net8.0")
        unchanged = next(item for item in result["graphs"] if item["target_framework"] == "net10.0")
        self.assertEqual(changed["target_framework"], "net8.0")
        self.assertEqual(changed["after_status"], "partial")
        self.assertEqual(changed["after_warnings"], ["Unresolved dependency"])
        self.assertEqual({item["change"] for item in changed["nodes"]}, {"added", "removed", "changed"})
        parent = next(item for item in changed["nodes"] if item["change"] == "changed")
        self.assertEqual(parent["before"]["direct_constraint"], "[1.0, )")
        self.assertEqual(parent["after"]["version"], "2.0")
        self.assertEqual({item["change"] for item in changed["edges"]}, {"added", "removed"})
        self.assertEqual(unchanged["runtime_identifier"], "linux-x64")
        self.assertEqual(unchanged["nodes"], [])
        self.assertEqual(unchanged["edges"], [])

        async with Client(create_server(self.root)) as client:
            response = await client.call_tool("compare_dependency_resolutions",
                                              {"before_path": "before.json", "after_path": "after.json"})
            self.assertFalse(response.is_error, response.content)
            self.assertEqual(response.structured_content["after"]["coverage"], "partial")

    async def test_rejects_bad_snapshots_and_paths(self):
        valid = snapshot([graph("net8.0", node("Parent", "1.0"), node("Child", "1.0"))])
        self.write("valid.json", valid)
        invalid = snapshot([graph("net8.0", node("Parent", "1.0"), node("Child", "1.0"))])
        invalid["graphs"][0]["edges"][0]["target"] = "missing"
        self.write("invalid.json", invalid)
        with self.assertRaises(ResolutionError):
            compare_dependency_resolutions(self.root, "valid.json", "invalid.json")
        with tempfile.TemporaryDirectory() as outside:
            external = Path(outside) / "external.json"
            external.write_text(json.dumps(valid))
            with self.assertRaises(ResolutionError):
                compare_dependency_resolutions(self.root, "valid.json", str(external))
            async with Client(create_server(self.root)) as client:
                response = await client.call_tool("compare_dependency_resolutions",
                                                  {"before_path": "valid.json", "after_path": str(external)})
                self.assertTrue(response.is_error)

    async def test_failed_restore_does_not_report_packages_as_removed(self):
        self.write("before.json", snapshot([graph("net8.0", node("Parent", "1.0"), node("Child", "1.0"))]))
        failed = snapshot([], "unavailable")
        failed["restoreStatus"] = "failed"
        failed["restoreExitCode"] = 1
        self.write("failed.json", failed)
        result = compare_dependency_resolutions(self.root, "before.json", "failed.json").model_dump()
        self.assertEqual(result["after"]["restore_status"], "failed")
        graph_result = result["graphs"][0]
        self.assertEqual(graph_result["after_status"], "unknown")
        self.assertEqual(graph_result["comparison"], "unavailable")
        self.assertEqual(graph_result["nodes"], [])
        self.assertEqual(graph_result["edges"], [])

    async def test_differing_scopes_do_not_imply_removal(self):
        self.write("before.json", snapshot([graph("net8.0", node("Parent", "1.0"), node("Child", "1.0"))]))
        after = snapshot([])
        after["scope"] = "Other.sln"
        self.write("after.json", after)
        result = compare_dependency_resolutions(self.root, "before.json", "after.json").model_dump()
        self.assertIn("scopes differ", result["limitations"][-1])
        self.assertEqual(result["graphs"][0]["comparison"], "unavailable")
        self.assertEqual(result["graphs"][0]["nodes"], [])


@unittest.skipUnless(shutil.which("dotnet") and _CLI.is_file(), "Built DepGraph CLI and .NET SDK required.")
class SnapshotIntegrationTests(unittest.IsolatedAsyncioTestCase):
    async def test_real_analyzer_snapshots_compare_through_mcp(self):
        with tempfile.TemporaryDirectory(prefix="depgraph-resolution-") as directory:
            root = Path(directory).resolve()
            feed = root / "feed"
            feed.mkdir()
            for version in ("1.0.0", "2.0.0"):
                for package in ("child", "parent"):
                    dependency = (f'<dependencies><group targetFramework="net10.0"><dependency '
                                  f'id="depgraph.child" version="[{version}]" /></group></dependencies>'
                                  if package == "parent" else "")
                    with ZipFile(feed / f"depgraph.{package}.{version}.nupkg", "w") as archive:
                        archive.writestr(f"depgraph.{package}.nuspec",
                                         f'<package><metadata><id>depgraph.{package}</id>'
                                         f'<version>{version}</version><authors>DepGraph</authors>'
                                         f'<description>Test</description>{dependency}</metadata></package>')
            (root / "NuGet.Config").write_text(
                '<configuration><packageSources><clear /><add key="local" value="./feed" /></packageSources>'
                '<config><add key="globalPackagesFolder" value="./cache" /></config></configuration>')
            (root / "Example.slnx").write_text('<Solution><Project Path="App.csproj" /></Solution>')
            (root / "App.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                '<NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>'
                '<PackageReference Include="depgraph.parent" /></ItemGroup></Project>')
            central = root / "Directory.Packages.props"

            def set_version(version):
                central.write_text(
                    '<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>'
                    '</PropertyGroup><ItemGroup><PackageVersion Include="depgraph.parent" '
                    f'Version="{version}" /></ItemGroup></Project>')

            async def analyze():
                env = os.environ.copy()
                env["MSBUILDDISABLENODEREUSE"] = "1"
                process = await asyncio.create_subprocess_exec(
                    "dotnet", str(_CLI), "analyze", "--solution", "Example.slnx", cwd=root, env=env,
                    stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
                )
                stdout, stderr = await asyncio.wait_for(process.communicate(), timeout=120)
                self.assertEqual(process.returncode, 0, (stdout + stderr).decode())

            set_version("1.0.0")
            await analyze()
            current = root / ".depgraph/reports/resolution-snapshot.json"
            (root / "before.json").write_bytes(current.read_bytes())
            set_version("2.0.0")
            await analyze()
            osv_directory = root / ".depgraph/osv"
            osv_directory.mkdir()
            with ZipFile(osv_directory / "nuget.zip", "w") as archive:
                archive.writestr("advisory.json", json.dumps({
                    "id": "OSV-fixture",
                    "affected": [{"package": {"ecosystem": "NuGet", "name": "depgraph.child"},
                                  "ranges": [{"type": "ECOSYSTEM",
                                              "events": [{"introduced": "0"}, {"fixed": "2.0.0"}]}]}],
                }))
            async with Client(create_server(root)) as client:
                result = await client.call_tool("compare_dependency_resolutions", {
                    "before_path": "before.json",
                    "after_path": ".depgraph/reports/resolution-snapshot.json",
                })
                self.assertFalse(result.is_error, result.content)
                graph_result = result.structured_content["graphs"][0]
                changed = {item["after"]["name"]: item for item in graph_result["nodes"]
                           if item["change"] == "changed"}
                self.assertEqual(changed["depgraph.child"]["before"]["version"], "1.0.0")
                self.assertEqual(changed["depgraph.child"]["after"]["version"], "2.0.0")
                self.assertEqual(changed["depgraph.parent"]["after"]["version_management"], "central")
                self.assertEqual(graph_result["edges"][0]["change"], "changed")
                remediation = await client.call_tool("find_remediating_parent_versions", {
                    "baseline_path": "before.json", "package_id": "depgraph.child", "advisory_id": "OSV-fixture",
                    "candidate_paths": [".depgraph/reports/resolution-snapshot.json"],
                })
                self.assertFalse(remediation.is_error, remediation.content)
                self.assertEqual(remediation.structured_content["candidates"][0]["outcome"],
                                 "outside_affected_range")
                self.assertEqual(remediation.structured_content["lowest_tested_parent_versions"][0]["version"],
                                 "2.0.0")


if __name__ == "__main__":
    unittest.main()
