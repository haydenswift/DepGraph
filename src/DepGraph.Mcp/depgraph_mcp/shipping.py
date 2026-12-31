import json
from pathlib import Path, PurePosixPath
from typing import Literal

from pydantic import BaseModel

from .dependency_paths import valid_package_id

_MAX_MANIFEST_BYTES = 32 * 1024 * 1024
_ASSET_GROUPS = ("runtime", "native", "resource", "resources", "runtimeTargets")
_KNOWN_RESTORE_FIELDS = frozenset((*_ASSET_GROUPS, "type", "dependencies", "compile", "build",
                                   "buildTransitive", "contentFiles"))


class ShippingError(Exception):
    pass


class Framework(BaseModel):
    name: str
    version: str


class ShippingAsset(BaseModel):
    asset: str
    kind: str
    status: Literal["present", "missing", "ambiguous", "unknown"]
    published_paths: list[str]
    framework_providers: list[str]


class ShippingInspection(BaseModel):
    package_id: str
    publish_directory: str
    deps_file: str | None
    runtimeconfig_file: str | None
    assets_file: str | None
    framework_deps_file: str | None
    target_framework: str | None
    runtime_identifier: str | None
    runtime_target: str | None
    deployment_mode: Literal["framework-dependent", "self-contained", "unknown"]
    frameworks: list[Framework]
    included_frameworks: list[Framework]
    roll_forward: str | None
    package_version_in_deps: str | None
    package_version_in_assets: str | None
    assets_target: str | None
    restore_include_assets: str | None
    restore_private_assets: str | None
    status: Literal["shipped", "framework-provided", "build-only", "absent-from-inspected-output", "unknown"]
    assets: list[ShippingAsset]
    build_assets: list[str]
    content_assets: list[str]
    warnings: list[str]
    limitations: list[str]


def _resolve(root: Path, value: str, *, directory: bool = False, within: Path | None = None) -> Path:
    if not value.strip():
        raise ShippingError("Paths must not be empty.")
    try:
        path = (root / value).resolve(strict=True)
    except (OSError, ValueError, RuntimeError) as error:
        raise ShippingError(f"Cannot resolve artifact path: {error}") from error
    if not path.is_relative_to(within or root):
        raise ShippingError("Artifact path must be inside the permitted repository directory.")
    if not (path.is_dir() if directory else path.is_file()):
        raise ShippingError("Artifact path is not a directory." if directory else "Artifact path is not a file.")
    return path


def _object(value: object, description: str) -> dict:
    if not isinstance(value, dict):
        raise ShippingError(f"{description} must be a JSON object.")
    return value


def _no_duplicates(pairs: list[tuple[str, object]]) -> dict:
    result = {}
    for key, value in pairs:
        if key in result:
            raise ShippingError(f"Manifest contains duplicate key: {key}")
        result[key] = value
    return result


def _read(path: Path) -> dict:
    try:
        with path.open("rb") as stream:
            data = stream.read(_MAX_MANIFEST_BYTES + 1)
        if len(data) > _MAX_MANIFEST_BYTES:
            raise ShippingError("Manifest exceeds the 32 MiB limit.")
        return _object(json.loads(data, object_pairs_hook=_no_duplicates), "Manifest")
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
        raise ShippingError(f"Cannot read manifest {path.name}: {error}") from error


def _choose(root: Path, publish: Path, explicit: str | None, suffix: str) -> Path | None:
    if explicit is not None:
        path = _resolve(root, explicit, within=publish)
        if not path.name.endswith(suffix):
            raise ShippingError(f"Selected manifest must end in {suffix}.")
        return path
    try:
        matches = sorted(publish.glob(f"*{suffix}"))
    except OSError as error:
        raise ShippingError(f"Cannot list publish directory: {error}") from error
    if len(matches) > 1:
        raise ShippingError(f"Multiple {suffix} files found; select one explicitly.")
    if not matches:
        return None
    return _resolve(root, str(matches[0]), within=publish)


def _frameworks(value: object, field: str) -> list[Framework]:
    if value is None:
        return []
    if not isinstance(value, list):
        raise ShippingError(f"{field} must be an array.")
    result = []
    for item in value:
        data = _object(item, field)
        if not isinstance(data.get("name"), str) or not isinstance(data.get("version"), str):
            raise ShippingError(f"{field} entries must contain name and version.")
        result.append(Framework(name=data["name"], version=data["version"]))
    return result


def _target(manifest: dict) -> tuple[str, dict]:
    target = _object(manifest.get("runtimeTarget"), "runtimeTarget").get("name")
    if not isinstance(target, str) or not target:
        raise ShippingError("Manifest runtimeTarget.name is missing.")
    targets = _object(manifest.get("targets"), "targets")
    return target, _object(targets.get(target), "selected runtime target")


def _library(target: dict, package_id: str) -> tuple[str | None, dict | None]:
    matches = []
    for key, value in target.items():
        parts = key.rsplit("/", 1)
        if len(parts) == 2 and parts[0].casefold() == package_id.casefold():
            matches.append((parts[1], _object(value, f"library {key}")))
    if len(matches) > 1:
        raise ShippingError(f"Multiple versions of {package_id} occur in the selected target.")
    return matches[0] if matches else (None, None)


def _safe_asset(asset: str) -> PurePosixPath:
    if "\\" in asset or not asset:
        raise ShippingError("Manifest contains an invalid asset path.")
    path = PurePosixPath(asset)
    if not path.parts or path.is_absolute() or any(part in (".", "..") for part in path.parts) or ":" in path.parts[0]:
        raise ShippingError("Manifest contains an unsafe asset path.")
    return path


def _asset_entries(library: dict, rid: str | None) -> tuple[list[tuple[str, str, dict]], bool]:
    entries = []
    skipped_rid = False
    for group in _ASSET_GROUPS:
        if group not in library:
            continue
        for asset, details in _object(library[group], group).items():
            path = _safe_asset(asset)
            info = _object(details, f"asset {asset}")
            if path.name == "_._":
                continue
            if group == "runtimeTargets" and (rid is None or info.get("rid") != rid):
                skipped_rid = True
                continue
            entries.append((asset, group, info))
    return entries, skipped_rid


def _candidates(asset: str, kind: str, info: dict) -> list[str]:
    path = _safe_asset(asset)
    if kind in ("resource", "resources") or (kind == "runtimeTargets" and info.get("assetType") == "resources"):
        locale = info.get("locale")
        if not isinstance(locale, str) or not locale or "/" in locale or "\\" in locale or locale in (".", ".."):
            return [str(path)]
        return list(dict.fromkeys([str(path), f"{locale}/{path.name}"]))
    return list(dict.fromkeys([str(path), path.name]))


def _mapping_supported(kind: str, info: dict) -> bool:
    if kind == "runtimeTargets" and info.get("assetType") not in ("runtime", "native", "resources"):
        return False
    if kind in ("resource", "resources") or (kind == "runtimeTargets" and info.get("assetType") == "resources"):
        locale = info.get("locale")
        return isinstance(locale, str) and bool(locale) and "/" not in locale and "\\" not in locale and locale not in (".", "..")
    return True


def _present(publish: Path, candidate: str) -> bool:
    path = _safe_asset(candidate)
    try:
        resolved = (publish / str(path)).resolve(strict=True)
        if not resolved.is_relative_to(publish):
            raise ShippingError(f"Published asset resolves outside the publish directory: {candidate}")
        return resolved.is_file()
    except FileNotFoundError:
        return False
    except (OSError, RuntimeError) as error:
        raise ShippingError(f"Cannot inspect published asset {candidate}: {error}") from error


def _framework_assets(manifest: dict, frameworks: list[Framework], rid: str | None,
                      runtime_target: str | None) -> dict[str, list[str]]:
    target_name, target = _target(manifest)
    manifest_rid = target_name.split("/", 1)[1] if "/" in target_name else None
    if runtime_target and target_name.split("/", 1)[0].casefold() != runtime_target.split("/", 1)[0].casefold():
        raise ShippingError("Framework manifest target does not match the publish target.")
    if rid and manifest_rid and rid.casefold() != manifest_rid.casefold():
        raise ShippingError("Framework manifest RID does not match the publish RID.")
    providers: dict[str, list[str]] = {}
    for key, library in target.items():
        parts = key.rsplit("/", 1)
        if len(parts) != 2 or not any(parts[0].casefold().startswith(
            framework.name.casefold() + ".runtime.") for framework in frameworks):
            continue
        entries, _ = _asset_entries(_object(library, f"framework library {key}"), manifest_rid)
        for asset, kind, _ in entries:
            if kind == "runtime":
                providers.setdefault(_safe_asset(asset).name.casefold(), []).append(key)
    return providers


def inspect_shipping_artifacts(
    root: Path,
    publish_directory: str,
    package_id: str,
    deps_file: str | None = None,
    runtimeconfig_file: str | None = None,
    assets_file: str | None = None,
    framework_deps_file: str | None = None,
) -> ShippingInspection:
    if not valid_package_id(package_id):
        raise ShippingError("Enter a valid NuGet package ID.")
    publish = _resolve(root, publish_directory, directory=True)
    deps_path = _choose(root, publish, deps_file, ".deps.json")
    config_path = _choose(root, publish, runtimeconfig_file, ".runtimeconfig.json")
    if deps_path and config_path and deps_path.name[:-10] != config_path.name[:-19]:
        raise ShippingError("Selected dependency and runtime configuration manifests belong to different applications.")
    assets_path = _resolve(root, assets_file) if assets_file is not None else None
    framework_path = _resolve(root, framework_deps_file) if framework_deps_file is not None else None
    warnings = []
    tfm = None
    frameworks: list[Framework] = []
    included: list[Framework] = []
    roll_forward = None
    mode: Literal["framework-dependent", "self-contained", "unknown"] = "unknown"
    if config_path:
        options = _object(_read(config_path).get("runtimeOptions"), "runtimeOptions")
        tfm = options.get("tfm")
        if tfm is not None and not isinstance(tfm, str):
            raise ShippingError("runtimeOptions.tfm must be a string.")
        if not tfm:
            warnings.append("Runtime configuration does not record a target framework.")
        frameworks = _frameworks(options.get("frameworks"), "frameworks")
        if options.get("framework") is not None:
            frameworks += _frameworks([options["framework"]], "framework")
        included = _frameworks(options.get("includedFrameworks"), "includedFrameworks")
        roll_forward = options.get("rollForward")
        if roll_forward is not None and not isinstance(roll_forward, str):
            raise ShippingError("runtimeOptions.rollForward must be a string.")
        if frameworks and not included:
            mode = "framework-dependent"
        elif included and not frameworks:
            mode = "self-contained"
        else:
            warnings.append("Runtime configuration does not uniquely establish deployment mode.")
    else:
        warnings.append("Runtime configuration is missing; TFM and deployment mode are unknown.")

    runtime_target = None
    rid = None
    deps_version = None
    deps_library = None
    deps_target = {}
    if deps_path:
        deps = _read(deps_path)
        runtime_target, deps_target = _target(deps)
        libraries = _object(deps.get("libraries"), "libraries")
        if any(identity not in libraries for identity in deps_target):
            raise ShippingError("Dependency manifest is missing library metadata for its selected target.")
        rid = runtime_target.split("/", 1)[1] if "/" in runtime_target else None
        deps_version, deps_library = _library(deps_target, package_id)
        if deps_library is not None:
            identity = next(key for key in deps_target if key.casefold() == f"{package_id}/{deps_version}".casefold())
            metadata = _object(libraries.get(identity), f"libraries.{identity}")
            if metadata.get("type") != "package":
                raise ShippingError("The selected dependency identity is not a NuGet package.")
    else:
        warnings.append("Dependency manifest is missing; package shipping status is unknown.")

    asset_target = None
    assets_version = None
    restored_library = None
    include_assets = None
    private_assets = None
    if assets_path:
        restored = _read(assets_path)
        targets = _object(restored.get("targets"), "assets targets")
        selected = f"{tfm}/{rid}" if tfm and rid else tfm
        matches = [key for key in targets if selected and key.casefold() == selected.casefold()]
        if len(matches) == 1:
            asset_target = matches[0]
            assets_version, restored_library = _library(_object(targets[asset_target], "assets target"), package_id)
            if restored_library is None:
                warnings.append("Package was not found in the selected restore target.")
            elif restored_library.get("type") != "package":
                warnings.append("The matching restore library is not a NuGet package.")
                restored_library = None
                assets_version = None
        else:
            warnings.append("Could not uniquely match the restore target to the publish TFM and RID.")
        if "project" in restored:
            project = _object(restored["project"], "assets project")
            framework_map = _object(project.get("frameworks", {}), "assets project frameworks")
            matches = [key for key in framework_map if tfm and key.casefold() == tfm.casefold()]
            if len(matches) == 1:
                details = _object(framework_map[matches[0]], "assets project framework")
                dependencies = _object(details.get("dependencies", {}), "assets direct dependencies")
                matches = [key for key in dependencies if key.casefold() == package_id.casefold()]
                if len(matches) == 1:
                    direct = _object(dependencies[matches[0]], "assets direct dependency")
                    include_assets = direct.get("include")
                    private_assets = direct.get("suppressParent")
                    if any(value is not None and not isinstance(value, str)
                           for value in (include_assets, private_assets)):
                        raise ShippingError("Recorded NuGet asset filters must be strings.")
    if deps_version and assets_version and deps_version.casefold() != assets_version.casefold():
        warnings.append("Published and restored package versions differ; restore evidence cannot classify this publish.")
        restored_library = None

    providers = {}
    if framework_path:
        providers = _framework_assets(_read(framework_path), frameworks, rid, runtime_target)
        if not providers:
            warnings.append("The supplied framework manifest did not match a referenced framework.")
    deps_entries, deps_skipped = _asset_entries(deps_library, rid) if deps_library is not None else ([], False)
    restored_entries, restored_skipped = _asset_entries(restored_library, rid) if restored_library is not None else ([], False)
    if deps_skipped or restored_skipped:
        warnings.append("RID-specific assets for other or unknown RIDs were not classified.")
    if deps_path and deps_library is None and not assets_path:
        warnings.append("Package was not found in the dependency manifest; supply restore assets for further evidence.")
    owners: dict[str, set[str]] = {}
    for identity, library in deps_target.items():
        entries, _ = _asset_entries(_object(library, f"library {identity}"), rid)
        for asset, kind, details in entries:
            for candidate in _candidates(asset, kind, details):
                owners.setdefault(candidate.casefold(), set()).add(identity.casefold())

    selected_entries = deps_entries if deps_library is not None else restored_entries
    identity = f"{package_id}/{deps_version}".casefold() if deps_version else None
    evidence = []
    for asset, kind, details in selected_entries:
        candidates = _candidates(asset, kind, details)
        found = [candidate for candidate in candidates if _present(publish, candidate)]
        ambiguous = any(len(owners.get(candidate.casefold(), set())) > 1 or
                        (identity is None and owners.get(candidate.casefold()))
                        for candidate in found)
        supported = _mapping_supported(kind, details)
        status = ("ambiguous" if ambiguous else "unknown" if not supported else
                  "present" if found else "missing")
        framework_providers = providers.get(_safe_asset(asset).name.casefold(), []) if kind == "runtime" else []
        evidence.append(ShippingAsset(asset=asset, kind=kind, status=status,
                                      published_paths=found, framework_providers=framework_providers))
    if any(item.status == "ambiguous" for item in evidence):
        warnings.append("Published paths are associated with multiple dependency entries.")
    if any(item.status == "unknown" for item in evidence):
        warnings.append("Some asset paths or types could not be mapped to publish output.")
    if deps_library is not None and not any(item.status == "present" for item in evidence):
        warnings.append("The package appears in the dependency manifest, but no unambiguous runtime asset was found.")
    build_assets = []
    content_assets = []
    unsupported_assets = []
    if restored_library is not None:
        unsupported_assets = sorted(set(restored_library) - _KNOWN_RESTORE_FIELDS)
        if unsupported_assets:
            warnings.append(f"Uninspected restore asset groups: {', '.join(unsupported_assets)}.")
        for group in ("build", "buildTransitive"):
            if group in restored_library:
                build_assets.extend(f"{group}:{name}" for name in _object(restored_library[group], group)
                                    if _safe_asset(name).name != "_._")
        if "contentFiles" in restored_library:
            content_assets = sorted(_object(restored_library["contentFiles"], "contentFiles"))
            if content_assets:
                warnings.append("Content assets may be copied separately and are not traced to published files.")
    compile_assets = _object(restored_library.get("compile", {}), "compile") if restored_library is not None else {}
    has_compile = any(_safe_asset(name).name != "_._" for name in compile_assets)

    status: Literal["shipped", "framework-provided", "build-only", "absent-from-inspected-output", "unknown"] = "unknown"
    if deps_library is not None and any(item.status == "present" for item in evidence):
        status = "shipped"
    elif (deps_path and deps_library is None and restored_library is not None and
          not restored_skipped and not content_assets and not unsupported_assets):
        if evidence and all(item.status == "missing" and item.framework_providers for item in evidence) and mode == "framework-dependent":
            status = "framework-provided"
        elif not evidence and build_assets and not has_compile:
            status = "build-only"
        elif evidence and all(item.status == "missing" for item in evidence):
            status = "absent-from-inspected-output"
    if status == "framework-provided":
        warnings.append("Matching assembly names in the supplied framework manifest do not establish the deployed host or package version.")
    elif status == "build-only":
        warnings.append("Build targets can produce or copy files not represented by these restore asset groups.")
    elif status == "absent-from-inspected-output":
        warnings.append("Absence is limited to the inspected manifest and expected paths.")
    return ShippingInspection(
        package_id=package_id, publish_directory=str(publish.relative_to(root)) or ".",
        deps_file=str(deps_path.relative_to(root)) if deps_path else None,
        runtimeconfig_file=str(config_path.relative_to(root)) if config_path else None,
        assets_file=str(assets_path.relative_to(root)) if assets_path else None,
        framework_deps_file=str(framework_path.relative_to(root)) if framework_path else None,
        target_framework=tfm, runtime_identifier=rid, runtime_target=runtime_target,
        deployment_mode=mode, frameworks=frameworks, included_frameworks=included, roll_forward=roll_forward,
        package_version_in_deps=deps_version, package_version_in_assets=assets_version,
        assets_target=asset_target, restore_include_assets=include_assets, restore_private_assets=private_assets,
        status=status, assets=evidence, build_assets=sorted(build_assets), content_assets=content_assets,
        warnings=warnings,
        limitations=[
            "File names and manifests are evidence, not proof of file identity, deployment, or runtime loading.",
            "Supplied restore and framework manifests may not match the publish or the installed host runtime.",
            "Build-only and absence describe recorded asset groups and inspected paths, not custom build outputs or bundles.",
        ],
    )
