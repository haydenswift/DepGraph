# DepGraph

DepGraph is a local-first dependency intelligence CLI for repository-specific .NET/NuGet analysis.

See [ROADMAP.md](ROADMAP.md) for planned capabilities and open decisions.

The initial implementation separates the command-line experience from the reusable analysis engine:

- `src/DepGraph.Cli` — command-line entry point and System.CommandLine definitions.
- `src/DepGraph.Core` — repository analysis, dependency graph, and knowledge-base logic.
- `src/DepGraph.Web` — TypeScript/React source for the offline HTML report.
- `tests/DepGraph.Core.Tests` — unit tests for core behavior.
- `spikes/roslyn-feasibility` — exploratory Roslyn and project-reference propagation prototypes.

## Getting started

```bash
dotnet build DepGraph.sln
dotnet run --project src/DepGraph.Cli -- --help
```

## Initial commands

```bash
depgraph init [--solution <path>]
depgraph analyze [--solution <path>]
depgraph report [--package <package-id>] [--format <text|json|html>]
```

`init` creates the repository-local `.depgraph` configuration and knowledge directories.

`analyze` restores the resolved solution, discovers NuGet packages, extracts Roslyn source usage,
adds evidence for resolved project-to-project call chains, and writes:

- `.depgraph/knowledge/<package-id>/profile.json`
- `.depgraph/knowledge/<package-id>/SKILL.md`
- `.depgraph/reports/analysis.json`

Each generated `SKILL.md` includes the solution-wide `dotnet nuget why` output
for that package, including available framework-specific dependency paths.
Terminal colour codes and trailing padding are removed while retaining the
dependency tree and project information.
Analysis runs the command once per package, which can add time for large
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

The HTML report's **Analysis Health** tab shows project outcomes, whether each
analyzed project's package-assets file was found, restore warnings, workspace
warnings, and known limitations. Project counts cover only projects loaded by
the MSBuild workspace; projects that failed to load may be absent. A present
assets file or an empty warning list does not prove completeness; only the
default `obj/project.assets.json` location is checked. Older reports
without health data show it as not recorded; rerun `analyze` to collect it.
Failed analysis or restore leaves the previous report in place, so check the
analysis timestamp. Restore warning capture is based on warning lines in
`dotnet restore` output.

The **Why this package?** report reconstructs dependency paths from each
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

For read-only upgrade suggestions, start a trusted local OpenAI-compatible
model server and make a model available there. From the DepGraph root, run:

```bash
dotnet run --project src/DepGraph.Cli -- serve \
  --repository "/path/to/analyzed/repository" --model "your-local-model"
```

Open the printed address and select **AI upgrade plan**. Choose a package and
target version, review the complete request, then explicitly approve sending
it to the local model. The default endpoint is
`http://127.0.0.1:11434/v1/chat/completions`; use `--model-endpoint` to select
another HTTP endpoint on `127.0.0.1`, and `--port 0` for an available dashboard
port. The service accepts only loopback model endpoints and does not use a
proxy or follow redirects. Model servers are trusted local programs and may
have their own network and logging behavior.

The context can include package names, project paths, source locations, symbols,
dependency graphs and warnings. No source files are read for the request, but
analysis warnings and symbols can contain sensitive text.
Only the shown request is sent, after approval. Evidence can be truncated and
the preview identifies omissions. Plans are unverified suggestions: no
target-version metadata is fetched, and no files, restores, builds or tests are
changed or run. The model must support OpenAI-compatible chat completions and
JSON-object responses. The service reads analysis once on startup; restart it
after a new analysis. The standalone HTML report remains offline and cannot
generate a plan without the local service.

The dashboard binds to `127.0.0.1` and uses origin and per-run token checks
against browser cross-origin requests. Other programs or users with local
access may still be able to access the service; use it only on a trusted host.
Avoid putting secrets in analysis data. Stop it with Ctrl+C.

Both `.sln` and `.slnx` solutions are supported. If the repository contains
multiple solutions, select one with `depgraph analyze --solution path/to/solution.slnx`
or configure it with `depgraph init --solution path/to/solution.slnx`.
