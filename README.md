# DepGraph

DepGraph is a local-first dependency intelligence CLI for repository-specific .NET/NuGet analysis.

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

`report` reads the latest analysis report:

- `depgraph report`
- `depgraph report --package Newtonsoft.Json`
- `depgraph report --format json`
- `depgraph report --package Newtonsoft.Json --format json`
- `depgraph report --format html`

The HTML report is written to `.depgraph/reports/dependency-graph.html` in the
target repository and can be opened directly, offline. Run `analyze` again to
include project references in older reports.

### Developing the report UI

The CLI embeds the prebuilt files in `src/DepGraph.Web/generated`, so users do
not need Node.js to generate reports. After editing the web application, rebuild
and commit those assets alongside the source:

```bash
cd src/DepGraph.Web
npm ci
npm run check
npm run build
npm test
```

Node.js 22.12–22.x, 24.x, or 26+ is required for web development. Run
`dotnet build` after rebuilding the assets to embed the updated UI.

Both `.sln` and `.slnx` solutions are supported. When more than one solution is
found, select one with `--solution` or configure it with `depgraph init --solution <path>`.
