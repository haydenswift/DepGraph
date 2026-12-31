import asyncio
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from mcp import Client, StdioServerParameters

from depgraph_mcp import dependency_paths
from depgraph_mcp.dependency_paths import DependencyPathError, get_dependency_paths, repository_path
from depgraph_mcp.server import create_server


class DependencyPathTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name).resolve()
        (self.root / "App.csproj").write_text("<Project />")

    async def asyncTearDown(self):
        self.temp.cleanup()

    async def test_passes_arguments_without_a_shell(self):
        real_exec = asyncio.create_subprocess_exec
        captured = []

        async def run_fake(*args, **kwargs):
            captured.append((args, kwargs))
            return await real_exec(sys.executable, "-c", "print('dependency paths')", **kwargs)

        with patch.object(dependency_paths.asyncio, "create_subprocess_exec", side_effect=run_fake):
            result = await get_dependency_paths(self.root, "Example.Package", "App.csproj", "net10.0")
        args, kwargs = captured[0]
        self.assertEqual(args, ("dotnet", "nuget", "why", str(self.root / "App.csproj"),
                                "Example.Package", "--framework", "net10.0"))
        self.assertEqual(kwargs["cwd"], self.root)
        self.assertEqual(kwargs["stdin"], asyncio.subprocess.DEVNULL)
        self.assertEqual(result.scope, "App.csproj")
        self.assertEqual(result.stdout.strip(), "dependency paths")

    async def test_rejects_bad_inputs_and_paths_outside_repository(self):
        with tempfile.TemporaryDirectory() as outside:
            external = Path(outside) / "Other.csproj"
            external.write_text("<Project />")
            for package in ("", "-bad", "a;rm", "a b", "a/b"):
                with self.subTest(package=package):
                    with self.assertRaises(DependencyPathError):
                        await get_dependency_paths(self.root, package)
            for scope in (str(external), "../outside.csproj", "App.txt", ""):
                with self.subTest(scope=scope):
                    with self.assertRaises(DependencyPathError):
                        await get_dependency_paths(self.root, "Example", scope)
            with self.assertRaises(DependencyPathError):
                await get_dependency_paths(self.root, "Example", "App.csproj", "--invalid")
            if hasattr(os, "symlink") and os.name != "nt":
                (self.root / "Link.csproj").symlink_to(external)
                with self.assertRaises(DependencyPathError):
                    await get_dependency_paths(self.root, "Example", "Link.csproj")

    async def test_command_failure_timeout_and_output_limit_are_errors(self):
        real_exec = asyncio.create_subprocess_exec

        async def check_script(script, error, timeout=None, limit=None):
            async def run_fake(*args, **kwargs):
                return await real_exec(sys.executable, "-c", script, **kwargs)

            with patch.object(dependency_paths.asyncio, "create_subprocess_exec", side_effect=run_fake), \
                 patch.object(dependency_paths, "_TIMEOUT_SECONDS", timeout or 60), \
                 patch.object(dependency_paths, "_MAX_OUTPUT_BYTES", limit or 512 * 1024):
                with self.assertRaises(error) as raised:
                    await get_dependency_paths(self.root, "Example")
                return raised.exception

        failure = await check_script("import sys; print('problem', file=sys.stderr); sys.exit(7)", DependencyPathError)
        self.assertIn("exit code 7", str(failure))
        self.assertIn("problem", str(failure))
        await check_script("import time; time.sleep(10)", TimeoutError, timeout=0.1)
        await check_script("print('x' * 20000)", DependencyPathError, limit=1024)

    async def test_mcp_reports_invalid_input_as_tool_error(self):
        async with Client(create_server(self.root)) as client:
            tools = await client.list_tools()
            self.assertEqual([tool.name for tool in tools.tools],
                             ["get_dependency_paths", "lookup_osv_advisories", "compare_dependency_resolutions",
                              "inspect_shipping_artifacts", "find_remediating_parent_versions"])
            result = await client.call_tool("get_dependency_paths", {"package_id": "-invalid"})
            self.assertTrue(result.is_error)
            self.assertIn("valid NuGet package ID", result.content[0].text)

    async def test_mcp_tool_switches_apply_without_restarting_the_server(self):
        controls = [
            ("mcpDependencyPathsEnabled", "get_dependency_paths", {"package_id": "Example"}),
            ("mcpAdvisoryLookupEnabled", "lookup_osv_advisories", {"package_id": "Example", "version": "1.0"}),
            ("mcpResolutionComparisonEnabled", "compare_dependency_resolutions",
             {"before_path": "missing", "after_path": "missing"}),
            ("mcpShippingInspectionEnabled", "inspect_shipping_artifacts",
             {"publish_directory": ".", "package_id": "Example"}),
            ("mcpRemediationEnabled", "find_remediating_parent_versions",
             {"baseline_path": "missing", "package_id": "Example", "advisory_id": "OSV-1"}),
        ]
        settings_dir = self.root / ".depgraph"
        settings_dir.mkdir()
        settings_path = settings_dir / "privacy.json"
        settings = {"osvLookupEnabled": True, "osvDownloadEnabled": False}
        settings.update({key: False for key, _, _ in controls})
        settings_path.write_text(json.dumps(settings))
        async with Client(create_server(self.root)) as client:
            for _, tool, args in controls:
                with self.subTest(tool=tool):
                    result = await client.call_tool(tool, args)
                    self.assertTrue(result.is_error)
                    self.assertIn("disabled in Privacy & sources", result.content[0].text)
            settings["mcpResolutionComparisonEnabled"] = True
            settings_path.write_text(json.dumps(settings))
            result = await client.call_tool("compare_dependency_resolutions",
                                            {"before_path": "missing", "after_path": "missing"})
            self.assertTrue(result.is_error)
            self.assertNotIn("disabled in Privacy & sources", result.content[0].text)
            settings["mcpResolutionComparisonEnabled"] = "true"
            settings_path.write_text(json.dumps(settings))
            invalid = await client.call_tool("compare_dependency_resolutions",
                                             {"before_path": "missing", "after_path": "missing"})
            self.assertTrue(invalid.is_error)
            self.assertIn("Privacy settings are invalid", invalid.content[0].text)

    async def test_mcp_reports_timeout_as_tool_error(self):
        real_exec = asyncio.create_subprocess_exec

        async def run_fake(*args, **kwargs):
            return await real_exec(sys.executable, "-c", "import time; time.sleep(10)", **kwargs)

        with patch.object(dependency_paths.asyncio, "create_subprocess_exec", side_effect=run_fake), \
             patch.object(dependency_paths, "_TIMEOUT_SECONDS", 0.1):
            async with Client(create_server(self.root)) as client:
                result = await client.call_tool("get_dependency_paths", {"package_id": "Example"})
                self.assertTrue(result.is_error)
                self.assertIn("timed out", result.content[0].text)

    def test_repository_must_exist_and_be_a_directory(self):
        with self.assertRaises(DependencyPathError):
            repository_path(self.root / "missing")
        with self.assertRaises(DependencyPathError):
            repository_path(self.root / "App.csproj")


@unittest.skipUnless(shutil.which("dotnet"), "The .NET SDK is required.")
class StdioIntegrationTests(unittest.IsolatedAsyncioTestCase):
    async def test_finds_transitive_dependency_through_stdio(self):
        with tempfile.TemporaryDirectory(prefix="depgraph-mcp-") as directory:
            root = Path(directory)
            feed = root / "feed"
            feed.mkdir()
            for name, dependency in (("depgraph.child", ""), ("depgraph.parent", """
                <dependencies><group targetFramework="net10.0">
                  <dependency id="depgraph.child" version="[1.0.0]" />
                </group></dependencies>""")):
                with ZipFile(feed / f"{name}.1.0.0.nupkg", "w") as archive:
                    archive.writestr(f"{name}.nuspec", f"""<?xml version="1.0"?>
                        <package><metadata><id>{name}</id><version>1.0.0</version>
                        <authors>DepGraph</authors><description>Test</description>{dependency}
                        </metadata></package>""")
            (root / "NuGet.Config").write_text("""<configuration><packageSources><clear />
                <add key="local" value="./feed" /></packageSources>
                <config><add key="globalPackagesFolder" value="./cache" /></config></configuration>""")
            (root / "App.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
                <ItemGroup><PackageReference Include="depgraph.parent" Version="1.0.0" /></ItemGroup>
                </Project>""")
            env = os.environ.copy()
            env["MSBUILDDISABLENODEREUSE"] = "1"
            restore = await asyncio.create_subprocess_exec(
                "dotnet", "restore", str(root / "App.csproj"), cwd=root, env=env,
                stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
            )
            stdout, stderr = await asyncio.wait_for(restore.communicate(), timeout=60)
            self.assertEqual(restore.returncode, 0, (stdout + stderr).decode())

            params = StdioServerParameters(
                command=sys.executable,
                args=["-m", "depgraph_mcp.server", "--repository", str(root)],
                env={"PYTHONPATH": str(Path(__file__).resolve().parents[1])},
            )
            async with Client(params) as client:
                tools = await client.list_tools()
                self.assertEqual([tool.name for tool in tools.tools],
                                 ["get_dependency_paths", "lookup_osv_advisories", "compare_dependency_resolutions",
                                  "inspect_shipping_artifacts", "find_remediating_parent_versions"])
                result = await client.call_tool("get_dependency_paths", {
                    "package_id": "depgraph.child",
                    "project_or_solution": "App.csproj",
                    "framework": "net10.0",
                })
                self.assertFalse(result.is_error, result.content)
                self.assertEqual(result.structured_content["scope"], "App.csproj")
                self.assertEqual(result.structured_content["framework"], "net10.0")
                output = result.structured_content["stdout"].lower()
                self.assertIn("depgraph.parent", output)
                self.assertIn("depgraph.child", output)
                default = await client.call_tool("get_dependency_paths", {"package_id": "depgraph.child"})
                self.assertFalse(default.is_error, default.content)
                self.assertEqual(default.structured_content["scope"], ".")
                self.assertIn("depgraph.parent", default.structured_content["stdout"].lower())
