# DepGraph MCP

The local MCP server exposes `get_dependency_paths` and
`lookup_osv_advisories` over stdio. The dependency-path tool runs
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

These settings are user-controlled, not administrator-enforced policy.
The dashboard protects its local API with a session token and origin checks;
a process with access to that token can call the refresh endpoint without the
dashboard confirmation. Use operating-system and network controls if stronger
enforcement is required. Neither these settings nor the MCP server sandbox
`dotnet nuget why`, which can independently run build logic and access the
network. C# analysis also checks its resolved NuGet versions against this
local dataset; run analysis again after refreshing it to update graph findings.
Missing, disabled, malformed or unsupported data is reported as incomplete.

Select an affected package in the dependency graph and choose **Investigate
with Copilot** to preview a prompt before opening it in VS Code. The link
contains the package ID, affected versions and instructions, but not project
paths or advisory details. URL handlers and system logs may record its
contents. Open the intended repository in VS Code and verify the selected
workspace and prompt before sending. Copilot may obtain additional context via
MCP and may send prompts and tool results to the configured model provider.
The handoff requests a read-only plan and does not itself run tools or edit
files; host permissions and approvals govern subsequent agent actions.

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

## Tests

```bash
.venv/bin/python -m unittest discover -s src/DepGraph.Mcp/tests -v
```

The integration test requires the .NET 10 SDK and uses a temporary local NuGet
feed; it does not contact an external package source.
