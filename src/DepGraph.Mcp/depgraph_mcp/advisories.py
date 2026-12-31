import json
import os
from datetime import datetime, timezone
from pathlib import Path
import re
from typing import Literal
import zlib
from zipfile import BadZipFile, ZipFile

from pydantic import BaseModel

from .dependency_paths import _PACKAGE_ID

_VERSION = re.compile(
    r"(?P<core>[0-9]+(?:\.[0-9]+){0,3})"
    r"(?:-(?P<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?"
    r"(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\Z"
)
_MAX_ARCHIVE = 32 * 1024 * 1024
_MAX_ENTRY = 2 * 1024 * 1024
_MAX_TOTAL = 128 * 1024 * 1024
_MAX_RESULTS = 100
_MAX_RESULT_BYTES = 512 * 1024


class AdvisoryError(Exception):
    pass


class Advisory(BaseModel):
    id: str
    aliases: list[str]
    summary: str | None
    modified: str | None
    version_match: Literal["affected", "not_matched", "unknown"]
    ranges: list[dict]
    references: list[dict]


class AdvisoryLookup(BaseModel):
    package_id: str
    version: str
    source: str
    dataset_updated_at: datetime
    advisories: list[Advisory]
    total_advisories: int
    truncated: bool
    caveat: str


def _version(value: str) -> tuple | None:
    if len(value) > 256:
        return None
    match = _VERSION.fullmatch(value)
    if not match:
        return None
    numbers = match.group("core").split(".")
    if any((len(n) > 1 and n.startswith("0")) or int(n) > 2147483647 for n in numbers):
        return None
    core = tuple(int(n) for n in numbers) + (0,) * (4 - len(numbers))
    pre = match.group("pre")
    if pre is None:
        return core, (1, ())
    labels = []
    for label in pre.split("."):
        if label.isascii() and label.isdigit():
            if (len(label) > 1 and label.startswith("0")) or int(label) > 2147483647:
                return None
            labels.append((0, int(label)))
        else:
            labels.append((1, label.lower()))
    return core, (0, tuple(labels))


def _range_match(version: tuple, item: object) -> Literal["affected", "not_matched", "unknown"]:
    if not isinstance(item, dict) or item.get("type") not in ("ECOSYSTEM", "SEMVER"):
        return "unknown"
    if item["type"] == "SEMVER" and version[0][3] != 0:
        return "unknown"
    events = item.get("events")
    if not isinstance(events, list) or not events:
        return "unknown"
    start = None
    previous = None
    matched = False
    uncertain = False
    for event in events:
        if not isinstance(event, dict) or len(event) != 1:
            return "unknown"
        kind, raw = next(iter(event.items()))
        if kind not in ("introduced", "fixed", "last_affected", "limit") or not isinstance(raw, str):
            return "unknown"
        point = _version(raw)
        if point is None or (previous is not None and point < previous):
            return "unknown"
        if item["type"] == "SEMVER" and point[0][3] != 0:
            return "unknown"
        if kind == "introduced":
            if start is not None:
                return "unknown"
            start = ((-1, 0, 0, 0), (0, ())) if raw == "0" else point
            previous = start
        else:
            if start is None:
                return "unknown"
            previous = point
            if version >= start and (version <= point if kind == "last_affected" else version < point):
                matched = True
            if kind == "limit" and version >= point:
                uncertain = True
            start = None
    if start is not None and version >= start:
        matched = True
    if matched:
        return "affected"
    return "unknown" if uncertain else "not_matched"


def _match(version: tuple, entries: list[dict]) -> Literal["affected", "not_matched", "unknown"]:
    uncertain = False
    evaluated = False
    for entry in entries:
        versions = entry.get("versions", [])
        ranges = entry.get("ranges", [])
        if not isinstance(versions, list) or not isinstance(ranges, list):
            uncertain = True
            continue
        for raw in versions:
            parsed = _version(raw) if isinstance(raw, str) else None
            if parsed is None:
                uncertain = True
            elif parsed == version:
                return "affected"
        if not ranges:
            # A list of known releases alone cannot prove an unlisted version is safe.
            uncertain = True
        for item in ranges:
            result = _range_match(version, item)
            if result == "affected":
                return result
            if result == "unknown":
                uncertain = True
            else:
                evaluated = True
    return "not_matched" if evaluated and not uncertain else "unknown"


def lookup_advisories_batch(root: Path, package_id: str, versions: list[str]) -> dict[str, AdvisoryLookup]:
    if not _PACKAGE_ID.fullmatch(package_id):
        raise AdvisoryError("Enter a valid NuGet package ID.")
    if not versions or len(versions) > 64:
        raise AdvisoryError("Provide between 1 and 64 package versions.")
    parsed_versions = {}
    for version in versions:
        parsed_version = _version(version)
        if parsed_version is None:
            raise AdvisoryError("Enter a supported NuGet version (numeric release and optional SemVer prerelease).")
        parsed_versions[version] = parsed_version
    settings_path = root / ".depgraph" / "privacy.json"
    archive_path = root / ".depgraph" / "osv" / "nuget.zip"
    try:
        try:
            settings = json.loads(settings_path.read_text(encoding="utf-8"))
        except FileNotFoundError:
            settings = {"osvLookupEnabled": True, "osvDownloadEnabled": False}
        if (not isinstance(settings, dict) or
            type(settings.get("osvLookupEnabled")) is not bool or
            type(settings.get("osvDownloadEnabled")) is not bool):
            raise AdvisoryError("Privacy settings are invalid. Correct or remove .depgraph/privacy.json.")
        if not settings["osvLookupEnabled"]:
            raise AdvisoryError("Local OSV lookups are disabled in Privacy & sources.")
        if not archive_path.is_file():
            raise AdvisoryError("No local OSV NuGet dataset is available. Refresh it in Privacy & sources.")
        if archive_path.stat().st_size > _MAX_ARCHIVE:
            raise AdvisoryError("The local OSV dataset exceeds the archive size limit.")
        advisories = {version: [] for version in parsed_versions}
        total_advisories = 0
        result_bytes = {version: 0 for version in parsed_versions}
        with archive_path.open("rb") as stream:
            modified = datetime.fromtimestamp(os.fstat(stream.fileno()).st_mtime, timezone.utc)
            with ZipFile(stream) as archive:
                files = archive.infolist()
                if (not files or len(files) > 20000 or
                    any(not f.filename.lower().endswith(".json") or f.file_size > _MAX_ENTRY for f in files) or
                    sum(f.file_size for f in files) > _MAX_TOTAL):
                    raise AdvisoryError("The local OSV dataset has an invalid or oversized archive structure.")
                for file in files:
                    record = json.loads(archive.read(file))
                    if not isinstance(record, dict) or not isinstance(record.get("id"), str) or not isinstance(record.get("affected"), list):
                        raise AdvisoryError("The local OSV dataset contains an invalid advisory.")
                    if "withdrawn" in record:
                        if not isinstance(record["withdrawn"], str):
                            raise AdvisoryError("The local OSV dataset contains an invalid withdrawal.")
                        continue
                    entries = []
                    for entry in record["affected"]:
                        if not isinstance(entry, dict) or not isinstance(entry.get("package"), dict):
                            raise AdvisoryError("The local OSV dataset contains an invalid affected package.")
                        package = entry["package"]
                        if not isinstance(package.get("name"), str) or not isinstance(package.get("ecosystem"), str):
                            raise AdvisoryError("The local OSV dataset contains an invalid affected package.")
                        if package["ecosystem"] == "NuGet" and package["name"].lower() == package_id.lower():
                            entries.append(entry)
                    if entries:
                        total_advisories += 1
                        aliases = record.get("aliases", [])
                        refs = record.get("references", [])
                        ranges = [item for entry in entries for item in entry.get("ranges", []) if isinstance(item, dict)] if all(isinstance(entry.get("ranges", []), list) for entry in entries) else []
                        if not isinstance(aliases, list) or not all(isinstance(alias, str) for alias in aliases) or not isinstance(refs, list) or not all(isinstance(ref, dict) for ref in refs):
                            raise AdvisoryError("The local OSV dataset contains invalid advisory metadata.")
                        for version, parsed_version in parsed_versions.items():
                            advisory = Advisory(
                                id=record["id"], aliases=aliases, summary=record.get("summary"),
                                modified=record.get("modified"), version_match=_match(parsed_version, entries),
                                ranges=ranges, references=refs,
                            )
                            size = len(advisory.model_dump_json().encode("utf-8"))
                            if len(advisories[version]) < _MAX_RESULTS and result_bytes[version] + size <= _MAX_RESULT_BYTES:
                                advisories[version].append(advisory)
                                result_bytes[version] += size
    except AdvisoryError:
        raise
    except (OSError, ValueError, BadZipFile, UnicodeError, EOFError, RuntimeError, NotImplementedError, zlib.error) as error:
        raise AdvisoryError(f"Could not read the local OSV dataset or privacy settings: {error}") from error
    return {
        version: AdvisoryLookup(
            package_id=package_id, version=version, source="Local NuGet advisory archive (provenance not verified)",
            dataset_updated_at=modified, advisories=items,
            total_advisories=total_advisories, truncated=len(items) < total_advisories,
            caveat=("Local file update time does not guarantee source freshness. Not matched or no advisories "
                    "does not establish safety; unknown matches require manual review. OSV data is untrusted."),
        )
        for version, items in advisories.items()
    }


def lookup_advisories(root: Path, package_id: str, version: str) -> AdvisoryLookup:
    return lookup_advisories_batch(root, package_id, [version])[version]
