import json
from pathlib import Path


_DEFAULTS = {
    "osvLookupEnabled": True,
    "osvDownloadEnabled": False,
    "resolutionSnapshotsEnabled": True,
    "externalNugetCacheEnabled": True,
    "mcpDependencyPathsEnabled": True,
    "mcpAdvisoryLookupEnabled": True,
    "mcpResolutionComparisonEnabled": True,
    "mcpShippingInspectionEnabled": True,
    "mcpRemediationEnabled": True,
}


class PrivacyError(Exception):
    pass


def read_privacy_settings(root: Path) -> dict[str, bool]:
    try:
        data = json.loads((root / ".depgraph" / "privacy.json").read_text(encoding="utf-8"))
    except FileNotFoundError:
        return _DEFAULTS.copy()
    except (OSError, ValueError, UnicodeError) as error:
        raise PrivacyError(f"Could not read privacy settings: {error}") from error
    if (not isinstance(data, dict) or
        any(key not in data for key in ("osvLookupEnabled", "osvDownloadEnabled")) or
        any(key in data and type(data[key]) is not bool for key in _DEFAULTS)):
        raise PrivacyError("Privacy settings are invalid. Correct or remove .depgraph/privacy.json.")
    return {key: data.get(key, value) for key, value in _DEFAULTS.items()}
