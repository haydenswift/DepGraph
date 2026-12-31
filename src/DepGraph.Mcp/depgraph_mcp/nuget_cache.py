import os
from pathlib import Path
import xml.etree.ElementTree as ET

from pydantic import BaseModel

from .advisories import _version
from .dependency_paths import valid_package_id

_MAX_DIRECTORY_ENTRIES = 2000
_MAX_VERSIONS = 25
_MAX_NUSPEC_BYTES = 1024 * 1024
_MAX_DEPENDENCIES = 50


class CacheError(Exception):
    pass


class CacheDependency(BaseModel):
    target_framework: str | None
    package_id: str
    constraint: str | None


class CachedVersion(BaseModel):
    version: str
    dependencies: list[CacheDependency]
    dependencies_truncated: bool
    error: str | None


class CachedPackage(BaseModel):
    package_id: str
    versions: list[CachedVersion]
    truncated: bool
    warning: str | None


def resolve_cache(root: Path, cache_directory: str) -> Path:
    if not cache_directory.strip():
        raise CacheError("Package cache directory must not be empty.")
    try:
        cache = (root / cache_directory).resolve(strict=True)
    except (OSError, ValueError, RuntimeError) as error:
        raise CacheError(f"Cannot resolve package cache: {error}") from error
    if not cache.is_dir():
        raise CacheError("Package cache path must be a directory.")
    return cache


def _read_nuspec(cache: Path, package: str, version: str, directory: Path) -> CachedVersion:
    try:
        spec = (directory / f"{package.lower()}.nuspec").resolve(strict=True)
        if not spec.is_relative_to(cache) or not spec.is_file():
            raise CacheError("Nuspec must be a file inside the selected cache.")
        with spec.open("rb") as stream:
            data = stream.read(_MAX_NUSPEC_BYTES + 1)
        if len(data) > _MAX_NUSPEC_BYTES:
            raise CacheError("Nuspec exceeds the 1 MiB limit.")
        text = data.decode("utf-8-sig")
        if "<!DOCTYPE" in text.upper() or "<!ENTITY" in text.upper():
            raise CacheError("Nuspec document type declarations are not supported.")
        metadata = ET.fromstring(text).find("{*}metadata")
        if metadata is None:
            raise CacheError("Nuspec has no metadata.")
        package_id = metadata.findtext("{*}id")
        package_version = metadata.findtext("{*}version")
        if (not package_id or package_id.casefold() != package.casefold() or
            not package_version or _version(package_version) != _version(version)):
            raise CacheError("Nuspec identity does not match the cache directory.")
        dependencies = metadata.find("{*}dependencies")
        results = []
        total = 0
        if dependencies is not None:
            groups = [(None, dependencies)] + [
                (group.get("targetFramework"), group) for group in dependencies.findall("{*}group")
            ]
            for framework, group in groups:
                if framework is not None and len(framework) > 512:
                    raise CacheError("Nuspec target framework is too long.")
                for dependency in group.findall("{*}dependency"):
                    identifier = dependency.get("id")
                    if not identifier or not valid_package_id(identifier):
                        raise CacheError("Nuspec contains an invalid dependency ID.")
                    constraint = dependency.get("version")
                    if constraint is not None and len(constraint) > 512:
                        raise CacheError("Nuspec dependency constraint is too long.")
                    total += 1
                    if len(results) < _MAX_DEPENDENCIES:
                        results.append(CacheDependency(target_framework=framework, package_id=identifier,
                                                       constraint=constraint))
        return CachedVersion(version=version, dependencies=results,
                             dependencies_truncated=total > len(results), error=None)
    except (OSError, ValueError, RuntimeError, UnicodeError, ET.ParseError, CacheError) as error:
        return CachedVersion(version=version, dependencies=[], dependencies_truncated=False,
                             error=f"Could not inspect cached nuspec: {error}")


def inspect_cached_package(cache: Path, package: str) -> CachedPackage:
    if not valid_package_id(package):
        raise CacheError("Invalid NuGet package ID in the recorded controls.")
    try:
        folder = (cache / package.lower()).resolve(strict=True)
    except FileNotFoundError:
        return CachedPackage(package_id=package, versions=[], truncated=False,
                             warning="Package is not present in the selected cache.")
    except (OSError, ValueError, RuntimeError) as error:
        raise CacheError(f"Cannot inspect cached package {package}: {error}") from error
    if not folder.is_relative_to(cache) or not folder.is_dir():
        raise CacheError(f"Cached package directory for {package} is outside the selected cache or is not a directory.")
    candidates = []
    scanned = 0
    truncated = False
    try:
        with os.scandir(folder) as entries:
            for entry in entries:
                scanned += 1
                if scanned > _MAX_DIRECTORY_ENTRIES:
                    truncated = True
                    break
                parsed = _version(entry.name)
                if parsed is None or not entry.is_dir(follow_symlinks=True):
                    continue
                directory = Path(entry.path).resolve(strict=True)
                if not directory.is_relative_to(cache):
                    raise CacheError(f"Cached version for {package} resolves outside the selected cache.")
                candidates.append((parsed, entry.name, directory))
    except (OSError, ValueError, RuntimeError) as error:
        raise CacheError(f"Cannot list cached versions for {package}: {error}") from error
    candidates.sort(key=lambda item: (item[0], item[1]))
    truncated |= len(candidates) > _MAX_VERSIONS
    versions = [_read_nuspec(cache, package, version, directory)
                for _, version, directory in candidates[:_MAX_VERSIONS]]
    return CachedPackage(package_id=package, versions=versions, truncated=truncated, warning=None)
