# DepGraph

> **Architecture reset:** C# analysis produces initial package skills and a
> limited report. The local Python MCP server can investigate NuGet dependency
> paths, locally cached OSV advisories, resolution snapshots, publish outputs
> and offline remediation candidates;
> other rich investigations are still scaffolds. Except for the current
> analysis section below, workflow descriptions are historical; some legacy
> integration tests remain skipped.

DepGraph is a local-first dependency intelligence CLI for repository-specific .NET/NuGet analysis.

See [ROADMAP.md](ROADMAP.md) for planned capabilities and open decisions.

The initial implementation separates the command-line experience from the reusable analysis engine:

- `src/DepGraph.Cli` — command-line entry point and System.CommandLine definitions.
- `src/DepGraph.Api` — local dashboard hosting, HTTP endpoints, and access checks.
- `src/DepGraph.Core` — repository analysis, dependency graph, and knowledge-base logic.
- `src/DepGraph.Mcp` — local Python MCP server for package investigation.
- `src/DepGraph.Web` — TypeScript/React source for the offline HTML report.
- `tests/DepGraph.Core.Tests` — unit tests for core behavior.
- `spikes/roslyn-feasibility` — exploratory Roslyn and project-reference propagation prototypes.

## Getting started

```bash
dotnet build DepGraph.sln
dotnet run --project src/DepGraph.Cli -- --help
```

To initialize a trusted target repository and set up its local MCP server:

```bash
depgraph init --with-mcp
```

This requires Python 3.11 or later on `PATH` and may download Python
dependencies from the configured package index. It writes a repository-local
environment and adds a DepGraph entry to `.mcp.json`; the generated entry
contains machine-specific paths, so review it before committing. For setup,
conflict handling and the manual alternative, see
[DepGraph MCP setup](src/DepGraph.Mcp/README.md).
The dashboard's **Privacy & sources** page controls local OSV lookups and
explicitly requested dataset downloads. These user-controlled settings are
not administrator-enforced; see the MCP setup for privacy and source details.

## Releasing the .NET tool

After a prerelease is published to nuget.org, install it with the .NET 10 SDK:

```bash
dotnet tool install --global DepGraph.Cli --prerelease
```

The Azure DevOps pipeline at `.pipelines/deploy.yml` builds the dashboard, runs
the .NET, web and MCP tests, and smoke-tests the packed `DepGraph.Cli` tool in
a temporary repository. The smoke test installs Python dependencies and checks
the MCP server and dashboard; it does not download the OSV dataset. Manual
runs on branches produce a `0.0.0-ci.<build-id>` artifact without publishing.
The release job uses a Windows agent and NuGet 7.6 to publish with the API-key
service connection.

Before the first release:

1. Create a NuGet service connection named `nuget-org` for
   `https://api.nuget.org/v3/index.json`, using an API key restricted to
   publishing `DepGraph.Cli`. Authorize only the release pipeline to use it.
   Confirm that the package ID is available and that you own it.
2. Create the Azure Pipelines environment `nuget-org`. The pipeline includes a
   manual validation step; users with **Queue builds** permission can approve
   it. For an independent, administrator-controlled gate, configure an
   approval check on the environment or service connection in Azure DevOps.
   Protect release tags, the pipeline and service connection from unauthorized
   changes.
3. Configure an Azure Pipeline using `.pipelines/deploy.yml`. Push a version tag
   such as `v0.1.0-beta.1`; after the build succeeds and the manual validation
   is approved, the release stage pushes the exact tested package.

NuGet package versions cannot be overwritten. Use a new version tag for each
release and rotate the scoped API key before it expires.

## Current C# analysis

Run `depgraph analyze` from the target repository, optionally specifying
`--solution <path>` for a `.sln` or `.slnx` file. Analysis automatically runs
`dotnet restore` and loads projects through MSBuild; only analyze trusted
repositories, since these operations can execute build logic and use
configured package sources.

The analyzer records C# projects and references, resolved NuGet packages by
project and target, and directly resolved source-symbol usage. The shared
evidence format is currently returned in memory and is not written to a file.
Analysis also writes a separate versioned resolution snapshot to
`.depgraph/reports/resolution-snapshot.json`. Save a copy before rerunning
analysis if you want to compare restores. If restore fails, analysis writes
`.depgraph/reports/failed-resolution-snapshot.json` without replacing the last
successful snapshot or report. Snapshots can contain sensitive paths, warnings
and dependency information; review them before sharing.
For each package, the orchestrator writes
`.depgraph/knowledge/<ecosystem>/<package>/SKILL.md` and a legacy-compatible
`.depgraph/reports/analysis.json`. Skills include recorded versions, usage,
available relationships and limitations. Skills point to the local OSV MCP
lookup, snapshot comparison, inspection of an existing publish output and
offline remediation investigation using supplied snapshots or a local NuGet
cache. Compatibility searches remain placeholders. Full context bundles are
not generated.

Output components use lowercase for ecosystems and NuGet package names.
Other package names preserve case by percent-encoding uppercase UTF-8 bytes.
Characters outside lowercase ASCII letters, digits, `-`, `_`, and `.` are
percent-encoded, as are trailing dots and the first character of reserved
Windows device names and the package name `_solution.md`. Existing unmarked
files and symbolic links are rejected; old non-namespaced skills are not
migrated. Destinations are checked before
writing, but an I/O failure during publication may leave some skills updated.

Usage is limited to the loaded compilation and does not establish the target
framework for each usage or cover dynamic usage, other target compilations or
project-call chains. The legacy report collapses versions and targets. Warnings
identify known incomplete work; absence of a warning does not prove completeness.
Analysis checks resolved NuGet versions against the local OSV dataset when
available. Refresh the dataset and rerun analysis to update red vulnerability
highlights. Missing data, unsupported ranges and incomplete resolutions are
reported as incomplete; no finding does not prove safety. The check is local
and does not send package names to OSV. Source freshness is not guaranteed.
Select an affected package and choose **Investigate with Copilot** to review
the prompt before opening VS Code. The URL contains the package ID and affected
versions, and Copilot may send prompts and tool results to its model provider.
Package skills include a shortest recorded dependency path and one direct
reference for each available project and target. Recorded references may be
implicit, graphs can be partial, and other paths may exist. Latest-version
lookups are not implemented in the new pipeline.

Snapshots retain project/target graphs, dependency constraints when available,
restore outcomes and coverage diagnostics. They preserve multiple recorded
controlling paths and identify centrally managed versions when NuGet records
that fact; they do not establish which file controls a version. External or
unmatched project references and incomplete graphs are reported, not assumed
complete. Projects the workspace never discovers may still be missing. See
[MCP resolution comparison](src/DepGraph.Mcp/README.md#resolution-comparison).

## Previous repository workflow (historical)

```bash
depgraph init [--solution <path>]
depgraph serve
```

`init` creates the repository-local `.depgraph` configuration and knowledge directories.
`serve` opens the local dashboard on **Analyse**, even before an analysis exists.
Select **Run analysis** to restore and analyze the configured solution,
update package knowledge and regenerate the offline HTML report. Progress and
errors are shown in the dashboard; expand **Analysis output** to view progress.
The dashboard refreshes when analysis completes. One analysis can run at a time
per dashboard service. Keep the service running until analysis finishes. Only
analyze trusted repositories:
restore and project loading can execute build logic. Use `--no-open` to print
the address without opening a browser, or `--repository <path>` to serve
another initialized repository. AI configuration is optional and is only needed
for AI planning.

The existing `depgraph analyze` and `depgraph report` commands remain available
for scripts and standalone use.

`analyze` restores the resolved solution, discovers NuGet packages, extracts Roslyn source usage,
adds evidence for resolved project-to-project call chains, and writes:

- `.depgraph/knowledge/<package-id>/profile.json`
- `.depgraph/knowledge/<package-id>/SKILL.md`
- `.depgraph/knowledge/<package-id>/references/usage.md`
- `.depgraph/knowledge/<package-id>/references/dependency-paths.md`
- `.depgraph/knowledge/<package-id>/references/vulnerabilities.md`
- `.depgraph/reports/analysis.json`

Each generated `SKILL.md` summarizes recorded versions by project and target,
representative dependency paths, source usage, warnings, and investigation
steps, along with known vulnerability advisories reported by NuGet. Summaries
are bounded; follow their links for the complete recorded
usage and solution-wide `dotnet nuget why` output, including available
framework-specific dependency paths. Terminal colour codes and trailing padding
are removed from the NuGet output. Analysis overwrites generated skills and
profiles; the reference files must be absent or have DepGraph's generated-file
marker before they can be overwritten.

The generated Markdown omits values of detected string literals, but other
evidence, paths, warnings, and NuGet output can still contain sensitive
information. The structured `profile.json` and `analysis.json` retain original
string-literal values; review all generated files before sharing them.

Analysis runs `dotnet package list --vulnerable --include-transitive` once per
solution using the configured NuGet audit sources (or package sources when no
audit sources are configured). This may access the network; DepGraph does not
add or change sources. NuGet can use cached advisory data and does not
establish source coverage or freshness, so an absence of findings is shown as
unknown, not safe. Failed or unreadable checks are reported as incomplete.
NuGet configuration and advisory suppressions may also affect results.
Advisory findings identify resolved versions, projects and frameworks; they do
not establish exploitability, fixed versions or upgrade compatibility.
The Dependencies graph marks packages red when any resolved version has a
reported advisory; select a package to inspect its affected versions and links.
Other packages are not necessarily safe. Run analysis again to add advisory
data to reports generated before this feature.

Latest-stable-version lookup is **disabled by default**. To enable it, add
`"latestStableLookup": true` to the existing `.depgraph/config.json` file.
On the next analysis, DepGraph queries enabled package sources from the NuGet
configuration effective at the solution directory, respecting package source
mapping. Package IDs are disclosed to the permitted sources. Authenticated
feeds may require additional credential-provider setup. Project-specific NuGet
configurations below the solution directory are not checked.

Each package skill reports the latest listed stable version **per source** and
the lookup time. Its package-details summary reports multiple resolved versions
when the project/target graphs disagree; the individual versions follow below.
NuGet may use its HTTP metadata cache (up to one hour); source
metadata itself may be stale. Missing, unmapped, inaccessible or timed-out
sources are reported as unknown, not as evidence that no newer version exists.
The result does not establish a safe fix, framework compatibility or a
recommended upgrade. Set the option to `false` to disable these lookups.
`depgraph init` rewrites `.depgraph/config.json`, so reapply the option after
reinitializing.

Select **Plan resolution** on an affected package to open a read-only workspace
with its advisories, observed usage, dependency paths and suggested investigation
steps. Fixed versions are not supplied by the NuGet check; consult the linked
advisories. An optional proposed version can be passed to the AI upgrade planner,
which includes recorded advisory evidence in the request preview. No files are
modified, no verification commands are run, and no model request is sent until
the existing explicit approval step.

Select **Download AI context bundle** on any package in the dependency graph to
download a ZIP containing its generated `SKILL.md`, Markdown references, and a
repository-investigation handoff prompt. The bundle is prepared locally and is
not sent to an AI provider. It excludes source files, `profile.json`, and the
full analysis report; paths, symbols, warnings, and other evidence may still
contain sensitive information, so review it before sharing with an integrated
AI assistant.

Analysis runs `dotnet nuget why` once per package, which can add time for large
solutions. If the command fails or returns no output, analysis fails instead
of writing incomplete knowledge or a new analysis report. Dependency paths
alone do not establish whether an upgrade is compatible.
The CLI prints analysis progress to standard error, including project and
package counts, while the final summary remains on standard output.

`report` reads the latest analysis report:

- `depgraph report`
- `depgraph report --package Newtonsoft.Json`
- `depgraph report --format json`
- `depgraph report --package Newtonsoft.Json --format json`
- `depgraph report --format html`

The HTML report is written to `.depgraph/reports/dependency-graph.html` in the
target repository and can be opened directly, offline. Run `analyze` again to
include project references, Analysis Health and package paths in older reports.

### Analysis evidence contract

The [static analysis evidence contract](src/DepGraph.Core/Models/analysis-evidence.md)
defines the versioned format intended for the future Python context generator.
It is not the existing dashboard report. The C# analyzer returns evidence in
memory; the MCP tool does not consume it yet.

### Analysis and skill generation code

The new analysis entry point is [`RepositoryAnalyzer`](src/DepGraph.Core/Functions/Analyze/RepositoryAnalyzer.cs).
It delegates to the C# source analyzer and calls the
[`PackageSkillWriter`](src/DepGraph.Core/Functions/Knowledge/PackageSkillWriter.cs)
scaffold with the shared evidence and each package. Python and TypeScript
analyzer stubs are present but are not yet selectable. The previous skill
generation implementation has been removed.

Each package skill links to `.depgraph/knowledge/<ecosystem>/_solution.md` for
shared producers and solution- and project-level diagnostics. Check the project
IDs when applying those diagnostics to a package. Rerun analysis to regenerate
both the shared file and package skills.

### Report contract and completeness

The analysis report follows the version 1 contract in
[`analysis-report.schema.json`](src/DepGraph.Core/Models/analysis-report.schema.json).
Unversioned reports with a `packages` array remain readable as legacy version 1;
missing project lists and references are treated as unavailable. JSON report
output labels these reports version 1. Null or unsupported versions and invalid
required fields are rejected before generating a report. In addition to the
schema, validation requires each usage record's package ID to match its parent
package and dependency graph references to name recorded nodes (both
case-insensitively).

Analysis warnings are saved in the report and displayed in text, JSON, and HTML
output; skipped projects or missing package assets can make results incomplete.
These warnings do not guarantee that all sources of incompleteness are detected.
Project-name collisions, framework-specific resolutions, and package-to-package
dependency chains are not yet fully represented in the existing graph and
package summaries.

The **Analyse** view's Analysis Health Check shows project outcomes, whether each
analyzed project's package-assets file was found, restore warnings, workspace
warnings, and known limitations. Project counts cover only projects loaded by
the MSBuild workspace; projects that failed to load may be absent. A present
assets file or an empty warning list does not prove completeness; only the
default `obj/project.assets.json` location is checked. Older reports
without health data show it as not recorded; rerun `analyze` to collect it.
Failed analysis or restore leaves the previous report in place, so check the
analysis timestamp. Restore warning capture is based on warning lines in
`dotnet restore` output.

Drag the divider beside the **Dependencies** graph or the **Integrations**
settings panel to resize it; the focused divider also supports the arrow, Home,
and End keys.
The **Why this package?** section reconstructs
dependency paths for the selected package from each
analyzed project's default `obj/project.assets.json`, retaining resolved
versions and target frameworks/runtime identifiers. Project references can
appear in paths. Missing assets, unresolved relationships, and skipped projects
can make results incomplete; warnings are shown in the report. Path exploration
is limited to 100 results, 40 dependency levels, or 50,000 search steps. Older
analyses must be rerun to record path data. Paths describe restored dependencies,
not runtime usage or upgrade compatibility.

### Developing the report UI

The CLI embeds the prebuilt files in `src/DepGraph.Web/generated`, so users do
not need Node.js to generate reports.

For live UI development, first install the web dependencies with `npm ci` in
`src/DepGraph.Web`, and run `analyze` once in the target repository. Then, from
the DepGraph root, run:

```bash
dotnet watch --project src/DepGraph.Cli --no-hot-reload run -- preview --repository "/path/to/analyzed/repository"
```

Open the printed `127.0.0.1` address. The preview listens only on localhost
and reads `.depgraph/reports/analysis.json` once at startup; restart it to
pick up a new analysis. CSS changes update without resetting the current view,
while JavaScript or TypeScript changes reload the page. Build errors appear in
the browser. The preview does not rerun analysis or write the standalone report
or generated assets. Use `--port 0` after `preview` to choose an available port,
or `--port <number>` to select one (the default is 5173). The CLI finds the
web source in its checkout even when launched from another directory; use
`--web-dir` to select a different source directory or if it cannot be found.
Repository paths are relative to the current directory. Stop the preview with
Ctrl+C.

After editing the web application, rebuild and commit the production assets
alongside the source:

```bash
cd src/DepGraph.Web
npm ci
npm run check
npm run build
npm test
```

Node.js 22.12–22.x, 24.x, or 26+ is required for web development. Run
`dotnet build` after rebuilding the assets to embed the updated UI.

### Local AI upgrade planning

**Historical:** The AI provider and upgrade-planning service have been removed.
The dashboard retains saved integration settings, but planning endpoints return
unavailable and do not send analysis to a model.

For read-only upgrade suggestions, install [Ollama](https://ollama.com/) and
start its local server. Download a model, for example:

```bash
ollama pull qwen2.5-coder:7b
```

Start the dashboard in an initialized repository and open **Integrations**.
Choose **Add connection**, enter the model and Ollama server URL (for example
`http://127.0.0.1:11434`), then select **Test connection** and **Save and
activate**. A name is optional; otherwise the card displays `Ollama - <model>`.
Create multiple connections and select a card to activate it and edit its
settings. The test only reads Ollama's model inventory: it checks reachability
and whether the model is installed, but does not run inference or send analysis
data. Changes take effect immediately. Select **Disable AI planning** to turn
it off.

Non-secret settings are stored in `.depgraph/integrations.db` in the analyzed
repository and survive analysis runs and restarts. Add this file and its SQLite
journal files to the target repository's ignore rules if they should not be
committed. Do not enter credentials or API keys in the endpoint or model name;
credential storage is not yet supported.

Alternatively, start the dashboard from the DepGraph root with a temporary
command-line configuration:

```bash
dotnet run --project src/DepGraph.Cli -- serve \
  --repository "/path/to/analyzed/repository" --ai-provider ollama --model "qwen2.5-coder:7b"
```

When `--model` is supplied, its command-line configuration (including
`--model-endpoint`) is initially active. If only `--model-endpoint` is supplied,
it initially overrides the saved endpoint; an endpoint alone does not enable AI.
Selecting or creating a connection in Integrations replaces command-line
settings for the current session and saves the selected connection. Command-line
options supplied on a subsequent start take effect again.

Select **AI upgrade plan**. Choose a package and target version, review the
complete request, then explicitly approve sending it to the local model.
`ollama` is the default and currently the only available AI provider. The default endpoint is
`http://127.0.0.1:11434/v1/chat/completions`; use `--model-endpoint` to select
another OpenAI-compatible HTTP endpoint on `127.0.0.1`, and `--port 0` for an
available dashboard port. DepGraph does not install Ollama, download a model,
or start the model server. The provider accepts only loopback model endpoints
and does not use a proxy or follow redirects. Model servers are trusted local
programs and may have their own network and logging behavior.

The context can include package names, project paths, source locations, symbols,
dependency graphs and warnings. No source files are read for the request, but
analysis warnings and symbols can contain sensitive text. Changing or disabling
the active integration invalidates previously reviewed requests; already
approved requests in progress may still finish.
Only the shown request is sent, after approval. Evidence can be truncated and
the preview identifies omissions. Plans are unverified suggestions: no
target-version metadata is fetched, and no files, restores, builds or tests are
changed or run. The model must support OpenAI-compatible chat completions and
JSON-object responses. Analysis started in the dashboard refreshes the service when it completes.
Restart the service after an analysis run externally via the CLI. The standalone
HTML report remains offline and cannot generate a plan without the local service.

The dashboard binds to `127.0.0.1` and uses origin and per-run token checks
against browser cross-origin requests. Other programs or users with local
access may still be able to access the service; use it only on a trusted host.
Avoid putting secrets in analysis data. Stop it with Ctrl+C.

Both `.sln` and `.slnx` solutions are supported. If the repository contains
multiple solutions, select one with `depgraph analyze --solution path/to/solution.slnx`
or configure it with `depgraph init --solution path/to/solution.slnx`.
