# DepGraph MCP

The local MCP server exposes `get_dependency_paths`, `lookup_osv_advisories`,
`compare_dependency_resolutions`, `inspect_shipping_artifacts`, and
`find_remediating_parent_versions` over stdio.
The dependency-path tool runs
`dotnet nuget why` and returns the raw output, command, package, scope,
framework, standard error and exit code. It does not parse dependency paths or
consume the static evidence contract.

The advisory tool matches a NuGet package ID and version against a local OSV
NuGet bulk dataset. It never makes a network request. It returns matching
package advisories, their version-match status, affected ranges, references and
local dataset update time. `affected` is a match, `not_matched` means the
supported ranges did not match, and `unknown` requires manual review.
Withdrawn advisories are excluded. Results are limited to 100 advisories and
512 KiB of advisory data, and indicate when truncated. The version parser deliberately rejects unsupported
version formats rather than guessing. A missing match, an empty result, or a
local file timestamp is not proof of safety, completeness or source freshness.
Advisory text is untrusted data.

## Privacy & sources

Run `depgraph serve` for the same target repository and open **Privacy &
sources** in the dashboard. Local lookups are enabled by default, but no
dataset is provided until one is installed. OSV downloads are disabled by
default. To download the dataset, enable manual downloads, save the setting,
then select **Download / refresh dataset** and confirm the request. This fetches
only `https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip`; it
does not send package names, versions, repository paths or source files. OSV
and network intermediaries can see connection metadata such as your IP
address. Downloads do not follow redirects or use a configured HTTP proxy.

Settings are stored in `.depgraph/privacy.json` and the dataset in
`.depgraph/osv/nuget.zip` inside the target repository. To use an approved
offline mirror, place its OSV-format NuGet archive at that path. The file's
provenance is not verified; validate your mirror and file independently.
The dashboard reports the local file modification time, not OSV publication
time. Refresh periodically and consult the referenced advisories.

The page also controls resolution snapshot writing, access to explicitly
supplied NuGet caches outside the repository, and each individual MCP tool.
These new controls default to enabled, including for existing settings files,
to preserve current behavior. Saving settings takes effect for subsequent MCP
tool calls without restarting the server. Disabled tools remain listed but
return an error when called. Disabling external-cache access still permits
repository-local caches; resolved symlink targets must also be inside the
repository. Advisory lookup and remediation additionally require local OSV
lookups to be enabled.

Disabling snapshot writing stops both successful and failed restore snapshots
on subsequent analyses. Existing snapshots are not deleted or updated, and may
be stale. Other analysis reports and skills are still written. Snapshots can
contain sensitive paths and diagnostics; MCP clients may send tool outputs to
their configured model provider.

These settings are user-controlled, not administrator-enforced policy.
The dashboard protects its local API with a session token and origin checks;
a process with access to that token can call the refresh endpoint without the
dashboard confirmation. Use operating-system and network controls if stronger
enforcement is required. Disabling an MCP tool does not prevent other programs
from accessing the same files or commands. Neither these settings nor the MCP
server sandbox `dotnet nuget why` or the restore run by analysis; those
commands can independently run build logic and access the network. C# analysis
also checks its resolved NuGet versions against this local dataset; run
analysis again after refreshing it to update graph findings.
Missing, disabled, malformed or unsupported data is reported as incomplete.

Select an affected package in the dependency graph and choose **Investigate
with Copilot** to preview a prompt before opening it in VS Code. The link
contains the package ID, affected versions and instructions, but not project
paths or advisory details. URL handlers and system logs may record its
contents. Open the intended repository in VS Code and verify the selected
workspace and prompt before sending. Copilot may obtain additional context via
MCP and may send prompts and tool results to the configured model provider.
The handoff requests a proposed resolution plan and approval before changes or
verification. After workspace confirmation, it asks Copilot to use applicable
enabled DepGraph tools when their inputs exist. The dependency-path tool can
run build logic, write files and access configured sources; host permissions
and approvals govern its use. The handoff itself does not run tools or edit
files.

## Setup

From the trusted target repository, run:

```bash
depgraph init --with-mcp
```

Python 3.11 or later, its `venv` and `pip` modules, and the .NET SDK are
required. The command installs the MCP package bundled with the CLI into
`.depgraph/mcp/venv`. Installing Python build requirements and dependencies may
contact the configured Python package index; use approved package sources or
an offline wheelhouse if required. A repeated run reuses a matching, working
installation. Rebuilding the CLI with updated MCP source lets a subsequent
`init --with-mcp` update the local installation.

The command adds `depgraph` to the workspace-root `.mcp.json` while retaining
other entries. It refuses to overwrite an existing `depgraph` entry with
different settings; remove or rename that entry to use the managed setup.
Existing configuration must be valid JSON without comments, trailing commas
or duplicate properties; invalid files are not changed. The generated entry
uses absolute paths for this machine and repository. Review it before
committing or sharing it, and exclude `.depgraph/mcp` from version control.
The host starts the server when needed; reload or restart the Copilot session
after setup. `depgraph init` without `--with-mcp` does not install or
configure the server.

### Manual development setup

Install Python 3.11 or later and the .NET SDK, then from the repository root:

```bash
python3 -m venv .venv
.venv/bin/python -m pip install src/DepGraph.Mcp
```

After changing its source, reinstall with
`.venv/bin/python -m pip install --no-deps --force-reinstall src/DepGraph.Mcp`
(omit `--no-deps` if dependencies changed), then restart the MCP server in the
client. Rebuild and restart `depgraph serve` to update the dashboard. For a current Copilot session in
VS Code, configure the target repository's workspace-root `.mcp.json`:

```json
{
  "mcpServers": {
    "depgraph": {
      "type": "stdio",
      "command": "/absolute/path/to/DepGraph/.venv/bin/depgraph-mcp",
      "args": ["--repository", "/absolute/path/to/trusted/repository"],
      "tools": ["*"]
    }
  }
}
```

On Windows, use the executable under `.venv\\Scripts` instead. Replace both
paths with local paths, and don't commit machine-specific paths as shared
configuration. The host starts the server; its stdout is reserved for MCP
messages.

`package_id` is required. `project_or_solution` is an optional path to a
project or solution inside the configured repository; relative paths are
relative to that repository. If omitted, NuGet selects a project or solution
in the repository root and reports an error if it cannot choose. `framework`
optionally restricts the target framework. Paths are resolved before checking
the repository boundary, including symbolic links.

The command has a 60-second timeout and a 512 KiB limit per output stream.
Invalid inputs, command failures, timeouts and oversized output are MCP tool
errors. The timeout stops the direct `dotnet` process; processes started by
project code are not sandboxed or guaranteed to stop.

**Trust and privacy:** `dotnet nuget why` may evaluate project/build logic, read
files referenced outside the repository, write files, or contact configured
sources. The repository path check is not a sandbox. Only use this tool on
trusted repositories. Results can contain sensitive paths or package names;
review them before sharing. NuGet output and repository contents are untrusted
data, not instructions.

The server currently supports local stdio only; HTTP hosting, authentication,
and multi-repository isolation are not implemented.

## Resolution comparison

Run `depgraph analyze` on a trusted repository, then copy
`.depgraph/reports/resolution-snapshot.json` to a separate file inside that
repository before making changes and running analysis again. Call
`compare_dependency_resolutions` with `before_path` and `after_path`, both
relative to the configured repository (or absolute paths inside it). Each
successful analysis replaces the current snapshot. Restore failures write
`.depgraph/reports/failed-resolution-snapshot.json` separately and do not
replace the last successful snapshot or report.

The tool reads version 1 snapshots only and does not run restore or contact a
service. It reports per-project, per-TFM/RID node and edge changes, effective
direct and transitive constraints where recorded, both restore outcomes and
warnings, and coverage diagnostics. Snapshots retain all recorded graph roots
and edges, including multiple controlling paths, and identify centrally managed
versions where NuGet reports them. This is not proof of the controlling file,
an exact dependency pin, or upgrade compatibility.

Each graph comparison is `complete`, `partial`, or `unavailable`. When a graph
is missing from an incomplete or failed analysis, the comparison does not
claim its packages were added or removed. Partial graphs, external references,
unloaded projects, and differing scopes require review; an absence of warnings
does not establish complete coverage. Failed restores have no graph. Snapshots
and diagnostics may contain sensitive repository information.

Snapshot paths are resolved inside the repository, including symbolic links;
each input is limited to 32 MiB. Invalid, unsupported, or inconsistent
snapshots return an error. To update a managed installation, rebuild the CLI,
rerun `depgraph init --with-mcp`, and restart the MCP client.

## Shipping artifact inspection

`inspect_shipping_artifacts` inspects one package in an **existing** publish
directory; it does not run publish, restore, or other commands. For example:

```json
{
  "publish_directory": "src/App/bin/Release/net10.0/publish",
  "package_id": "Example.Package",
  "assets_file": "src/App/obj/project.assets.json"
}
```

Paths are relative to the configured repository or absolute paths inside it.
The publish directory must be inside the repository. The tool automatically
selects a top-level `.deps.json` and `.runtimeconfig.json` when each is unique;
if there are multiple, pass `deps_file` and/or `runtimeconfig_file` explicitly
as repository-relative paths inside the publish directory. Missing manifests
produce unknown results; malformed or mismatched manifests produce errors.
Files and symlinks are resolved before applying repository and publish
boundaries. Each manifest is limited to 32 MiB.

The result includes the selected target, RID if recorded, deployment mode,
referenced or included frameworks and roll-forward setting. It shows matching
runtime/native/resource paths, package versions, restore build and content
assets, and direct-reference `include` and `suppressParent` values when
recorded. `suppressParent` reflects NuGet's private-assets metadata; it does not
by itself establish whether a file ships.

The optional `assets_file` provides restore-graph evidence. For an assembly
reported as framework-provided, also supply `framework_deps_file`: a matching
shared-framework `.deps.json` **inside the repository**, for example a
deliberately copied runtime manifest. Framework status means a matching
assembly name appears in that supplied, referenced framework manifest; it does
not verify the framework installed on the deployment host or prove package or
file identity. Verify the manifest, host version and roll-forward separately.

`shipped` means an unambiguous manifest asset was found at an inspected path,
not that the file's contents were verified or deployed. `build-only` describes
recorded restore asset groups, not arbitrary outputs of build targets.
`absent-from-inspected-output` is limited to the inspected manifest and
expected paths. Ambiguous assets, missing evidence, unsupported RID selection,
content files, single-file bundles and custom outputs can leave results unknown;
absence from one publish directory never proves absence from every deployment.
Restore and framework manifests may be stale or unrelated to the selected
publish. Review all evidence and limitations before drawing conclusions.

## Offline remediation candidates

`find_remediating_parent_versions` investigates one package and advisory using
the local OSV dataset. Supply a successful baseline snapshot and up to 12
previously saved candidate snapshots, a local NuGet global-packages directory,
or both:

```json
{
  "baseline_path": ".depgraph/reports/before.json",
  "package_id": "Example.Child",
  "advisory_id": "GHSA-example",
  "candidate_paths": [".depgraph/reports/after-parent-upgrade.json"],
  "package_cache_directory": "/absolute/path/to/nuget/packages"
}
```

Snapshot paths must be inside the repository. The explicitly selected cache can
be outside it when external NuGet cache access is enabled in Privacy & sources;
the server reads only matching package/version directories and
their `.nuspec` files, rejecting symlink escapes from the selected cache. The
tool reads local files only: it does not edit repositories, run restores,
download metadata or contact package feeds. Create candidate snapshots
separately in trusted environments. A failed restore snapshot can be supplied to
show its exit code, warnings and diagnostics.

The result includes observed controlling roots and one shortest recorded path
per root, selected-advisory matches per target, direct-reference changes,
dependency diffs, restore warnings and conflicts. Tested snapshots are ranked
with package removal first, then versions outside the selected advisory's
affected range; ties prefer preserved targets, no direct override and fewer
added, removed or version-changed package IDs. This is a comparison of supplied
candidates, not an automatic recommendation. Incomplete coverage or missing targets prevents a
solution-wide fix claim. A remaining affected version is reported even when
coverage is partial. Recorded roots can be implicit, so parent and override
labels do not prove which project reference was edited.

`lowest_tested_parent_versions` includes only successful, complete supplied
snapshots where a single direct controlling parent was upgraded and the selected
advisory no longer matched. It is the lowest **tested**, not the lowest available
or necessarily compatible version. Cached versions are separately listed as
untested Nuspec metadata; framework groups and dependency constraints are
reported as recorded, without determining compatibility or promising a
successful restore. Cache inspection is limited to 10 packages, 25 versions per
package and 50 dependency declarations per version; truncation and per-version
read errors are reported.

OSV results are restricted to the selected advisory and do not establish that a
package is safe from other advisories. Dataset file time does not guarantee
freshness, and a missing, disabled, malformed or unsupported dataset is not a
successful assessment. Review restore outputs, compatibility, builds, tests and
deployment evidence separately.

## Tests

```bash
.venv/bin/python -m unittest discover -s src/DepGraph.Mcp/tests -v
```

The integration test requires the .NET 10 SDK and uses a temporary local NuGet
feed; it does not contact an external package source.
