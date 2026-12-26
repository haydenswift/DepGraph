# DepGraph

DepGraph is a local-first dependency intelligence CLI for repository-specific .NET/NuGet analysis.

The initial implementation separates the command-line experience from the reusable analysis engine:

- `src/DepGraph.Cli` — command-line entry point and System.CommandLine definitions.
- `src/DepGraph.Core` — repository analysis, dependency graph, and knowledge-base logic.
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
depgraph report [--package <package-id>] [--format <text|json>]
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

Classic `.sln` files are currently supported. `.slnx` needs conversion or project-based solution discovery in a later phase.
