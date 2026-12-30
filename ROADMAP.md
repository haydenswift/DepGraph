# DepGraph roadmap

> **Architecture reset:** C# analysis produces initial package skills and a
> limited report. Rich MCP investigations and full context bundles are not
> implemented. The current-state and completed-feature descriptions below
> document the previous implementation and need reassessment for the new pipeline.

## Vision

DepGraph is a local-first dependency intelligence tool for .NET repositories.
Its primary interface is an offline-capable web report backed by evidence from
repository analysis. It should help developers understand architecture,
investigate package risks, and make informed changes even in large enterprise
solutions.

This is a planning document, not a commitment to a specific design or schedule.
Unless marked otherwise, items below are proposed.

## Current starting point

- The CLI provides `init`, `analyze`, `report`, `preview`, and `serve`
  commands.
- Analysis restores a solution, discovers NuGet packages, collects Roslyn
  source evidence, and writes repository-local package profiles, `SKILL.md`
  files, and an analysis report.
- The standalone HTML report has architecture and dependency views, search,
  filtering, package drilldown, zoom, and draggable nodes. Health Check reports
  analysis completeness; the Dependencies sidebar shows dependency paths.
  Its UI source is a TypeScript/React app embedded in the CLI.
- Health Check (Analysis Health) shows outcomes for projects loaded by MSBuild,
  restore and workspace warnings, package-assets availability, and known
  limitations. Projects that never load into the workspace may be absent from
  these counts.
- Project-to-project references and project-to-package direct/transitive
  associations are recorded. The package-path report also records resolved
  dependency relationships from project assets per target framework/runtime.
- The `incremental` analyzer parameter is not currently used by the CLI and
  does not implement incremental analysis.
- Classic `.sln` and XML `.slnx` solutions are supported for discovery and
  analysis. Select a solution explicitly when a repository contains multiple.
- Generated package `SKILL.md` files include cleaned, solution-wide
  `dotnet nuget why` output. Analysis reports progress while it runs.
- The development preview reuses an existing analysis and supports live
  frontend updates without rerunning analysis or rewriting the report.
- The local dashboard can start before analysis and run analysis from the
  browser, showing progress and regenerating the offline HTML report.
- An optional local service provides read-only AI upgrade suggestions. It
  previews the exact request and requires approval before sending it to a
  separately configured local model server. It uses a startup analysis
  snapshot, does not modify files or run tests, and reports omitted evidence.
  Dashboard-triggered analysis refreshes the snapshot when complete.
  The standalone HTML remains offline. Integration has been exercised with a
  mock model, not a real local model.
- Analysis and UI behavior have not been validated at the scale of the intended
  monolith. Coverage or a successful analysis does not prove correctness.

## Principles and guardrails

- Keep repository data local by default. Online advisory lookups, AI providers,
  telemetry, and other external services must be explicit and configurable.
- Distinguish observed facts, inferred relationships, and unknowns. Display
  evidence, confidence, provenance, analysis warnings, and data freshness.
- Do not describe a package as unused, safe, vulnerable, or fixed without
  sufficient evidence. Static analysis cannot fully resolve reflection,
  dynamic loading, configuration, or runtime behavior.
- Separate read-only investigation from actions that modify files, run
  commands, contact services, or create pull requests. Show intended changes
  and require appropriate approval.
- Treat repositories, package metadata, advisory content, and generated context
  as untrusted input. Protect secrets and avoid sending source code to external
  services without explicit authorization.
- Preserve compatibility with existing reports where practical, and surface
  unsupported formats or incomplete results instead of silently guessing.

## Proposed phases

### 1. Report contract and correctness

- [x] Define a versioned analysis/report schema and typed C# and TypeScript
      models. Validate data at report generation and loading boundaries.
- [x] Define compatibility and migration behavior for existing reports;
      clearly explain malformed or unsupported reports.
- [ ] Use stable project and package identities, including project paths and
      resolved package versions. Account for projects with duplicate names.
- [ ] Preserve target-framework and, where relevant, runtime-identifier
      distinctions instead of collapsing potentially different resolutions.
- [ ] Record all analyzed projects and their references, including isolated
      projects, together with skipped projects and workspace/restore warnings.
- [ ] Add representative fixtures and integration tests for `.sln` and `.slnx`,
      direct and transitive dependencies, multiple frameworks and versions,
      source usage, project-call propagation, and incomplete analysis.
- [ ] Measure precision and recall against a manually reviewed fixture, and
      establish reproducible baseline measurements for larger solutions.

### 2. Dependency graph and reporting

**Architecture reporting**

- [ ] Explore project-to-project references and their direction, with search,
      filters, project details, and focused drilldown.
- [ ] Report cycles, highly connected projects, and potentially affected
      projects for a selected change.
- [ ] Show project paths, target frameworks, and package dependencies.

**Package reporting**

- [x] Capture actual package-to-package dependency edges from restored assets.
      Explain **why a package is present** with one or more dependency paths.
- [x] Add Why this package? information with project/framework paths and
      warnings about incomplete analysis.
- [ ] Show direct and transitive dependencies by project, framework, and resolved
      version, including multiple versions and version inconsistencies.
- [ ] Show source locations, symbols, and confidence for observed usage.
- [ ] Identify packages with no *observed* source usage without claiming they
      are unused; explain possible dynamic or configuration-based use.

**Evidence, exploration, and output**

- [x] Add a Health Check view for recorded project outcomes, assets
      availability, restore and workspace warnings, and analysis limitations.
- [x] Add a live UI development preview based on a saved analysis, without
      regenerating the standalone report.
- [ ] Show analysis timestamp, solution, schema version, skipped/failed work,
      data sources, limitations, and the evidence behind each finding.
- [ ] Provide navigable tables as well as graphs, plus search, filters, focused
      subgraphs, and saved views.
- [ ] Support offline HTML and structured JSON; consider CSV, SBOM, and
      review/CI-friendly summaries.
- [ ] Compare analyses to show added, removed, or changed projects, packages,
      versions, references, observed usage, and eventually advisories.
- [ ] Provide evidence-backed potential impact views for upgrades and removals,
      without presenting inferred impact as a guaranteed outcome.

### 3. Large-solution experience

- [ ] Benchmark analysis time and memory, generated report size, and browser
      load, search, interaction, and rendering responsiveness.
- [ ] Use representative workloads and set measurable acceptance thresholds
      based on baseline results and the target environment.
- [ ] Avoid rendering every node and edge at once; investigate progressive
      loading, focused graphs, virtualized tables, and alternative renderers.
- [ ] Investigate indexing, caching, incremental layout, and Web Workers where
      measurements demonstrate a need. Preserve offline operation.
- [ ] Test large graphs and accessible keyboard/screen-reader workflows.

### 4. Vulnerabilities and actionable context

- [x] Include cleaned `dotnet nuget why` output for each package in its
      generated `SKILL.md`, preserving dependency trees and project details.
- [ ] Integrate vulnerability scanning with explicit, configurable advisory
      sources, offline behavior, provenance, freshness, and error reporting.
- [ ] Match advisories to resolved package versions and show affected projects,
      dependency paths, severity, advisory links, and available fixed versions.
- [ ] Reflect scanning coverage, missing data, and stale advisory information in
      the web report; do not imply that absence of findings means safety.
- [ ] Explore license reporting and policy flags where reliable metadata exists.
- [ ] Improve generated `SKILL.md` context for vulnerability resolution:
      include affected versions/frameworks, dependency paths, usage evidence,
      advisory provenance, known fixed versions, and relevant verification steps.
- [ ] Keep generated context deterministic and distinguish verified facts from
      suggested remediation. Avoid inventing fixes or treating a suggested
      upgrade as validated.

### 5. Incremental analysis and pull requests

- [ ] Implement incremental analysis with a correct full-analysis fallback.
      Define invalidation for source, project and solution files, dependency and
      lock files, target frameworks, SDK/tool versions, configuration, and
      advisory data.
- [ ] Handle added, renamed, and deleted projects, packages, and context files;
      do not leave stale results or delete unrelated user files.
- [ ] Prove incremental results match a clean full analysis for representative
      changes, including dependency and project-reference changes.
- [ ] Run analysis on pull requests and generate new or updated context files.
      Decide whether results are artifacts, PR comments, committed changes, or
      a configurable combination.
- [ ] Define permissions and trust boundaries for PRs, especially forks:
      untrusted code must not gain access to secrets or write privileges.
- [ ] Make CI failures, incomplete analysis, and changes to generated context
      visible; avoid overwriting human-authored content without a defined policy.

### 6. Organisation configuration and policy

- [ ] Define repository and organisation-level settings and precedence,
      validation, versioning, and actionable error messages.
- [ ] Explore configurable standards for dependency versions, approved sources,
      vulnerability severities, licenses, exemptions, and required checks.
- [ ] Support scoped, justified, reviewable exceptions with an owner and expiry
      where appropriate, and show applied policies in reports.
- [ ] Decide which policies are informational and which can fail CI; avoid
      changing existing workflows without explicit configuration.

### 7. AI-assisted investigation

- [x] Separate AI request preparation and generation behind a provider
      interface, with a local Ollama-compatible provider as the default.
- [x] Provide a read-only upgrade-plan view backed by an optional local service
      and an OpenAI-compatible local model server. Show the exact context and
      request for review and require approval before making a model request.
- [x] Display AI suggestions, evidence links, and unknowns separately from
      verified analysis. Validate response shape and cited evidence IDs.
- [ ] Test the local-model integration with real compatible model servers and
      document model compatibility, setup, and resource requirements.
- [ ] Explore an in-browser chat for discussing possible package-upgrade
      implications, grounded in report evidence and linked source locations.
- [ ] Make provider choice, credentials, data boundaries, and transmission
      explicit. Redact or exclude sensitive data according to policy.
- [ ] Show what context is shared, identify uncertainty, and distinguish AI
      suggestions from verified analysis and test results.
- [ ] Decide whether chat is available offline and how it relates to the
      standalone static report versus an optional local or hosted service.

### 8. Assisted vulnerability patching

- [ ] Explore initiating a remediation from the web app, starting with a
      preview of affected dependencies, proposed changes, and potential impact.
- [ ] Define an optional trusted execution component: a standalone local HTML
      file cannot safely edit a repository or run tests by itself.
- [ ] Require explicit approval and apply organisational policy, least-privilege
      permissions, and auditability before making changes or creating a PR.
- [ ] Restore, build, and run configurable tests/checks; report failures and
      unresolved advisories. Never claim success solely because a version changed.
- [ ] Provide a reviewable diff and recovery guidance, and preserve unrelated
      user changes. No automatic merge or deployment without separate policy.

### 9. Package and deploy

- [ ] Decide supported operating systems, .NET SDK/runtime versions, and
      installation methods, such as a .NET tool and CI integration.
- [ ] Package the CLI and embedded web assets reproducibly; document frontend
      rebuild requirements, versioning, upgrades, and compatibility.
- [ ] Define release, signing/provenance, dependency maintenance, and
      installation/upgrade smoke tests.
- [ ] Document local, enterprise, and optional hosted deployment choices,
      including configuration, permissions, and data retention.

## Open decisions

- **Reporting:** Which reports are essential for the first release, who are
  their intended audiences, and what should be interactive versus exported?
- **Guardrails:** Which checks are mandatory, configurable, or advisory? Who
  approves exceptions and remediation actions?
- What representative repository sizes and performance thresholds define
  success? How should analysis completeness and correctness be measured?
- Which advisory and license sources are acceptable, including offline or
  enterprise-hosted options?
- Where should generated context live, and should it be committed to the
  repository or published as a CI artifact?
- Should pull-request automation create commits, comments, checks, or artifacts,
  and under what permissions?
- Which AI providers and deployment models are permitted, and exactly what
  repository context may leave the organisation?
- What review, testing, approval, and rollback policies govern automated patches?
