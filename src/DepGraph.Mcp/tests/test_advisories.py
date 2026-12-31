import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from mcp import Client

from depgraph_mcp.advisories import AdvisoryError, lookup_advisories, lookup_advisories_batch
from depgraph_mcp.server import create_server


def advisory(identifier, events=None, versions=None, **extra):
    entry = {"package": {"ecosystem": "NuGet", "name": "Example.Package"}}
    if events is not None:
        entry["ranges"] = [{"type": "ECOSYSTEM", "events": events}]
    if versions is not None:
        entry["versions"] = versions
    return {"id": identifier, "affected": [entry], **extra}


class AdvisoryTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.folder = self.root / ".depgraph" / "osv"
        self.folder.mkdir(parents=True)

    async def asyncTearDown(self):
        self.temp.cleanup()

    def dataset(self, records):
        with ZipFile(self.folder / "nuget.zip", "w") as archive:
            for index, record in enumerate(records):
                archive.writestr(f"{index}.json", json.dumps(record))

    async def test_shared_nuget_version_cases(self):
        fixture = Path(__file__).resolve().parents[3] / "tests" / "DepGraph.Core.Tests" / "Fixtures" / "Osv" / "matching.json"
        for case in json.loads(fixture.read_text()):
            with self.subTest(version=case["version"], affected=case["affected"]):
                record = advisory("GHSA-test")
                record["affected"][0].update(case["affected"])
                self.dataset([record])
                result = lookup_advisories(self.root, "Example.Package", case["version"])
                self.assertEqual(result.advisories[0].version_match, case["expected"])

    async def test_range_boundaries_prereleases_and_withdrawals(self):
        self.dataset([
            advisory("fixed", [{"introduced": "0"}, {"fixed": "2.0.0"}]),
            advisory("last", [{"introduced": "1.0.0-rc.1"}, {"last_affected": "1.0.0"}]),
            advisory("limited", [{"introduced": "0"}, {"limit": "1.0.0"}]),
            advisory("withdrawn", [{"introduced": "0"}], withdrawn="2025-01-01T00:00:00Z"),
        ])
        for version, expected in [
            ("0.0.0-alpha", ["affected", "not_matched", "affected"]),
            ("1.0.0-rc.2", ["affected", "affected", "affected"]),
            ("1.0.0", ["affected", "affected", "unknown"]),
            ("2.0", ["not_matched", "not_matched", "unknown"]),
        ]:
            with self.subTest(version=version), patch("socket.socket", side_effect=AssertionError("network used")):
                result = lookup_advisories(self.root, "EXAMPLE.package", version)
                self.assertEqual([item.version_match for item in result.advisories], expected)
                self.assertEqual(result.total_advisories, 3)
                self.assertIn("does not establish safety", result.caveat)

    async def test_batch_reads_one_archive_and_matches_each_version(self):
        self.dataset([advisory("fixed", [{"introduced": "0"}, {"fixed": "2.0.0"}])])
        with patch("depgraph_mcp.advisories.ZipFile", wraps=ZipFile) as archive:
            results = lookup_advisories_batch(self.root, "Example.Package", ["1.0.0", "2.0.0"])
        self.assertEqual(archive.call_count, 1)
        self.assertEqual(results["1.0.0"].advisories[0].version_match, "affected")
        self.assertEqual(results["2.0.0"].advisories[0].version_match, "not_matched")

    async def test_versions_only_and_unsupported_ranges_are_uncertain(self):
        self.dataset([
            advisory("exact", versions=["1.0.0+build"]),
            advisory("unlisted", versions=["2.0.0"]),
            advisory("unsupported", [{"introduced": "0"}]),
        ])
        with ZipFile(self.folder / "nuget.zip", "r") as archive:
            records = [json.loads(archive.read(name)) for name in archive.namelist()]
        records[2]["affected"][0]["ranges"][0]["type"] = "GIT"
        self.dataset(records)
        result = lookup_advisories(self.root, "Example.Package", "1.0")
        self.assertEqual([item.version_match for item in result.advisories], ["affected", "unknown", "unknown"])

    async def test_missing_disabled_and_malformed_data_report_errors(self):
        with self.assertRaisesRegex(AdvisoryError, "No local OSV"):
            lookup_advisories(self.root, "Example", "1.0")
        self.dataset([advisory("example", [{"introduced": "0"}])])
        settings = self.root / ".depgraph" / "privacy.json"
        settings.write_text('{"osvLookupEnabled":false,"osvDownloadEnabled":false}')
        with self.assertRaisesRegex(AdvisoryError, "disabled"):
            lookup_advisories(self.root, "Example.Package", "1.0")
        settings.write_text('{"osvLookupEnabled":"true"}')
        with self.assertRaisesRegex(AdvisoryError, "invalid"):
            lookup_advisories(self.root, "Example.Package", "1.0")
        settings.write_text("null")
        with self.assertRaisesRegex(AdvisoryError, "invalid"):
            lookup_advisories(self.root, "Example.Package", "1.0")
        settings.unlink()
        self.dataset([{"id": "bad", "affected": [None]}])
        with self.assertRaisesRegex(AdvisoryError, "invalid affected"):
            lookup_advisories(self.root, "Example.Package", "1.0")
        (self.folder / "nuget.zip").write_bytes(b"not a zip")
        with self.assertRaisesRegex(AdvisoryError, "Could not read"):
            lookup_advisories(self.root, "Example.Package", "1.0")

    async def test_mcp_lookup_and_unavailable_error(self):
        async with Client(create_server(self.root)) as client:
            result = await client.call_tool("lookup_osv_advisories", {"package_id": "Example.Package", "version": "1.0"})
            self.assertTrue(result.is_error)
            self.dataset([advisory("GHSA-test", [{"introduced": "0"}, {"fixed": "1.1.0"}])])
            result = await client.call_tool("lookup_osv_advisories", {"package_id": "Example.Package", "version": "1.0"})
            self.assertFalse(result.is_error, result.content)
            self.assertEqual(result.structured_content["advisories"][0]["version_match"], "affected")

    async def test_bounded_results_explicitly_report_truncation(self):
        self.dataset([advisory(f"GHSA-{i}", [{"introduced": "0"}]) for i in range(101)])
        result = lookup_advisories(self.root, "Example.Package", "1.0")
        self.assertEqual(result.total_advisories, 101)
        self.assertEqual(len(result.advisories), 100)
        self.assertTrue(result.truncated)
        self.dataset([advisory("large", [{"introduced": "0"}], summary="x" * (512 * 1024))])
        result = lookup_advisories(self.root, "Example.Package", "1.0")
        self.assertEqual(result.total_advisories, 1)
        self.assertEqual(result.advisories, [])
        self.assertTrue(result.truncated)
