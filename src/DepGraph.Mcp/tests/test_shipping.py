import asyncio
import json
import os
from pathlib import Path
import shutil
import tempfile
import unittest

from mcp import Client

from depgraph_mcp.server import create_server
from depgraph_mcp.shipping import ShippingError, inspect_shipping_artifacts

_TARGET = ".NETCoreApp,Version=v10.0"


class ShippingTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name).resolve()
        self.publish = self.root / "publish"
        self.publish.mkdir()

    async def asyncTearDown(self):
        self.temp.cleanup()

    def write_json(self, path, value):
        path.write_text(json.dumps(value))

    def manifests(self, target, libraries, *, rid=None, self_contained=False):
        target_name = f"{_TARGET}/{rid}" if rid else _TARGET
        self.write_json(self.publish / "App.deps.json", {
            "runtimeTarget": {"name": target_name}, "targets": {target_name: target},
            "libraries": {name: {"type": "package"} for name in target},
        })
        runtime = {"tfm": "net10.0"}
        framework = {"name": "Microsoft.AspNetCore.App", "version": "10.0.0"}
        runtime["includedFrameworks" if self_contained else "frameworks"] = [framework]
        self.write_json(self.publish / "App.runtimeconfig.json", {"runtimeOptions": runtime})
        restored = {name: {"type": "package", **item} for name, item in libraries.items()}
        self.write_json(self.root / "project.assets.json", {
            "targets": {f"net10.0/{rid}" if rid else "net10.0": restored},
            "project": {"frameworks": {"net10.0": {"dependencies": {
                "Example": {"include": "Compile, Build", "suppressParent": "All"},
            }}}},
        })

    def inspect(self, package, **kwargs):
        return inspect_shipping_artifacts(self.root, "publish", package,
                                          assets_file="project.assets.json", **kwargs)

    async def test_detects_published_runtime_and_resources(self):
        package = {"runtime": {"lib/net10.0/Example.dll": {}},
                   "resources": {"lib/net10.0/fr/Example.resources.dll": {"locale": "fr"}}}
        self.manifests({"Example/1.0": package}, {"Example/1.0": package})
        (self.publish / "Example.dll").write_bytes(b"fixture")
        (self.publish / "fr").mkdir()
        (self.publish / "fr/Example.resources.dll").write_bytes(b"fixture")
        result = self.inspect("example")
        self.assertEqual(result.status, "shipped")
        self.assertEqual(result.deployment_mode, "framework-dependent")
        self.assertEqual(result.target_framework, "net10.0")
        self.assertEqual({path for item in result.assets for path in item.published_paths},
                         {"Example.dll", "fr/Example.resources.dll"})
        self.assertEqual(result.package_version_in_deps, "1.0")
        self.assertEqual(result.restore_private_assets, "All")
        self.assertEqual(result.restore_include_assets, "Compile, Build")
        async with Client(create_server(self.root)) as client:
            response = await client.call_tool("inspect_shipping_artifacts", {
                "publish_directory": "publish", "package_id": "Example", "assets_file": "project.assets.json",
            })
            self.assertFalse(response.is_error, response.content)
            self.assertEqual(response.structured_content["status"], "shipped")

    async def test_self_contained_rid_and_unselected_runtime_assets(self):
        library = {"runtimeTargets": {
            "runtimes/linux-x64/native/libexample.so": {"rid": "linux-x64", "assetType": "native"},
            "runtimes/win-x64/native/example.dll": {"rid": "win-x64", "assetType": "native"},
        }}
        self.manifests({"Example/1.0": library}, {"Example/1.0": library},
                       rid="linux-x64", self_contained=True)
        (self.publish / "libexample.so").write_bytes(b"fixture")
        result = self.inspect("Example")
        self.assertEqual(result.status, "shipped")
        self.assertEqual(result.deployment_mode, "self-contained")
        self.assertEqual(result.runtime_identifier, "linux-x64")
        self.assertEqual(result.assets_target, "net10.0/linux-x64")
        self.assertEqual(len(result.assets), 1)
        self.assertTrue(any("RID-specific" in warning for warning in result.warnings))

    async def test_build_only_and_framework_provided_require_evidence(self):
        build = {"build": {"build/net10.0/Tool.targets": {}}, "compile": {"lib/net10.0/_._": {}}}
        framework_package = {"runtime": {"lib/net10.0/Framework.dll": {}}}
        self.manifests({}, {"Tool/1.0": build, "Framework.Package/1.0": framework_package})
        tool = self.inspect("Tool")
        self.assertEqual(tool.status, "build-only")
        self.assertEqual(tool.build_assets, ["build:build/net10.0/Tool.targets"])
        framework = self.inspect("Framework.Package")
        self.assertEqual(framework.status, "absent-from-inspected-output")
        self.write_json(self.root / "framework.deps.json", {
            "runtimeTarget": {"name": f"{_TARGET}/linux-x64"},
            "targets": {f"{_TARGET}/linux-x64": {
                "Microsoft.AspNetCore.App.Runtime.linux-x64/10.0.16":
                    {"runtime": {"Framework.dll": {}}},
            }},
        })
        result = self.inspect("Framework.Package", framework_deps_file="framework.deps.json")
        self.assertEqual(result.status, "framework-provided")
        self.assertEqual(result.assets[0].framework_providers,
                         ["Microsoft.AspNetCore.App.Runtime.linux-x64/10.0.16"])
        self.assertTrue(any("installed host" in item for item in result.limitations))

    async def test_missing_manifests_mismatches_and_collisions_are_not_shipping_proof(self):
        missing = inspect_shipping_artifacts(self.root, "publish", "Example")
        self.assertEqual(missing.status, "unknown")
        self.assertEqual(missing.deployment_mode, "unknown")
        library = {"runtime": {"lib/net10.0/Shared.dll": {}}}
        self.manifests({"Example/1.0": library, "Other/1.0": library}, {"Example/1.0": library})
        (self.publish / "Shared.dll").write_bytes(b"fixture")
        collision = self.inspect("Example")
        self.assertEqual(collision.status, "unknown")
        self.assertEqual(collision.assets[0].status, "ambiguous")
        (self.publish / "App.deps.json").unlink()
        self.assertEqual(self.inspect("Example").status, "unknown")

    async def test_content_assets_and_version_mismatch_remain_unknown(self):
        content = {"build": {"build/Tool.targets": {}},
                   "contentFiles": {"contentFiles/any/any/plugin.dll": {"copyToOutput": True}}}
        self.manifests({}, {"Tool/1.0": content})
        result = self.inspect("Tool")
        self.assertEqual(result.status, "unknown")
        self.assertEqual(result.content_assets, ["contentFiles/any/any/plugin.dll"])
        library = {"runtime": {"lib/net10.0/Example.dll": {}}}
        self.manifests({"Example/2.0": library}, {"Example/1.0": library})
        result = self.inspect("Example")
        self.assertEqual(result.status, "unknown")
        self.assertTrue(any("versions differ" in warning for warning in result.warnings))

    async def test_restore_resource_and_unrecognized_groups_are_not_build_only(self):
        resource = {"build": {"build/Tool.targets": {}},
                    "resource": {"lib/net10.0/fr/Tool.resources.dll": {"locale": "fr"}}}
        self.manifests({}, {"Tool/1.0": resource})
        result = self.inspect("Tool")
        self.assertEqual(result.status, "absent-from-inspected-output")
        self.assertEqual(result.assets[0].kind, "resource")
        self.assertEqual(result.assets[0].status, "missing")
        unknown = {"build": {"build/Tool.targets": {}}, "frameworkAssemblies": {"Some.dll": {}}}
        self.manifests({}, {"Tool/1.0": unknown})
        result = self.inspect("Tool")
        self.assertEqual(result.status, "unknown")
        self.assertTrue(any("frameworkAssemblies" in warning for warning in result.warnings))

    async def test_unmapped_resource_and_missing_library_metadata_are_not_absence(self):
        resource = {"resource": {"lib/net10.0/fr/Tool.resources.dll": {}}}
        self.manifests({}, {"Tool/1.0": resource})
        result = self.inspect("Tool")
        self.assertEqual(result.status, "unknown")
        self.assertEqual(result.assets[0].status, "unknown")
        self.write_json(self.publish / "App.deps.json", {
            "runtimeTarget": {"name": _TARGET},
            "targets": {_TARGET: {"Other/1.0": {}}},
            "libraries": {},
        })
        with self.assertRaises(ShippingError):
            self.inspect("Tool")

    async def test_rejects_bad_manifests_outside_paths_and_ambiguous_selection(self):
        self.manifests({}, {})
        (self.publish / "Other.deps.json").write_text("{}")
        with self.assertRaises(ShippingError):
            self.inspect("Example")
        with tempfile.TemporaryDirectory() as external:
            with self.assertRaises(ShippingError):
                inspect_shipping_artifacts(self.root, external, "Example")
            async with Client(create_server(self.root)) as client:
                response = await client.call_tool("inspect_shipping_artifacts",
                                                  {"publish_directory": external, "package_id": "Example"})
                self.assertTrue(response.is_error)
            outside = Path(external) / "Outside.dll"
            outside.write_bytes(b"fixture")
            (self.publish / "Outside.dll").symlink_to(outside)
            library = {"runtime": {"lib/net10.0/Outside.dll": {}}}
            self.manifests({"Example/1.0": library}, {"Example/1.0": library})
            (self.publish / "Other.deps.json").unlink()
            with self.assertRaises(ShippingError):
                self.inspect("Example")
        (self.publish / "App.deps.json").write_text('{"runtimeTarget":{},"runtimeTarget":{}}')
        with self.assertRaises(ShippingError):
            self.inspect("Example")


@unittest.skipUnless(shutil.which("dotnet"), ".NET SDK required")
class ShippingPublishIntegrationTests(unittest.IsolatedAsyncioTestCase):
    async def test_inspects_real_framework_dependent_publish(self):
        with tempfile.TemporaryDirectory(prefix="depgraph-publish-") as directory:
            root = Path(directory).resolve()
            (root / "feed").mkdir()
            (root / "NuGet.Config").write_text(
                '<configuration><packageSources><clear /><add key="local" value="./feed" /></packageSources>'
                '<config><add key="globalPackagesFolder" value="./cache" /></config></configuration>')
            library = root / "library"
            library.mkdir()
            (library / "Example.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                '<PackageId>Shipping.Example</PackageId><Version>1.0.0</Version>'
                '<NuGetAudit>false</NuGetAudit></PropertyGroup></Project>')
            (library / "Example.cs").write_text("public class Example {}")
            app = root / "app"
            app.mkdir()
            (app / "App.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                '<OutputType>Exe</OutputType><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>'
                '<PackageReference Include="Shipping.Example" Version="1.0.0" /></ItemGroup></Project>')
            (app / "Program.cs").write_text("public class Program { public static void Main() {} }")

            async def run(*arguments):
                env = os.environ.copy()
                env["MSBUILDDISABLENODEREUSE"] = "1"
                process = await asyncio.create_subprocess_exec(
                    "dotnet", *arguments, cwd=root, env=env,
                    stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
                )
                stdout, stderr = await asyncio.wait_for(process.communicate(), timeout=120)
                self.assertEqual(process.returncode, 0, (stdout + stderr).decode())

            await run("pack", str(library / "Example.csproj"), "-o", str(root / "feed"))
            await run("publish", str(app / "App.csproj"), "--self-contained", "false",
                      "-o", str(root / "publish"))
            result = inspect_shipping_artifacts(root, "publish", "Shipping.Example",
                                                assets_file="app/obj/project.assets.json")
            self.assertEqual(result.status, "shipped")
            self.assertEqual(result.deployment_mode, "framework-dependent")
            self.assertEqual(result.package_version_in_deps, "1.0.0")
            self.assertIn("Example.dll", result.assets[0].published_paths)


if __name__ == "__main__":
    unittest.main()
