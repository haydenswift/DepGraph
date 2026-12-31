# Remediation improvement roadmap

## Summary

Move DepGraph from **"this vulnerable package is present"** to an
evidence-backed answer to:

> What controls it, which changes could resolve it, does it ship, and how
> should the change be verified?

The three proposed tools form a strong first milestone:

1. **`compare_dependency_resolutions`** — show what actually changed between
   two restore graphs.
2. **`find_remediating_parent_versions`** — identify and validate candidate
   parent upgrades.
3. **`inspect_shipping_artifacts`** — distinguish restore-graph presence from
   deployment evidence.

## Starting point

DepGraph already records per-project, per-target dependency graphs and observed
source usage, and checks resolved versions against a local OSV dataset.
However, the shared evidence is currently **in memory only**, and generated
package skills contain placeholders for shipping and remediation evidence. The
MCP server currently exposes dependency paths and local advisory lookup only.
See [README.md](README.md), [AnalysisEvidence.cs](src/DepGraph.Core/Models/AnalysisEvidence.cs),
and [MCP README](src/DepGraph.Mcp/README.md).

The roadmap also warns that much of its historical current-state description
needs reassessment after the architecture reset: [ROADMAP.md](ROADMAP.md).

## Proposed plan

### Phase 1 — Evidence foundations and graph comparison

- Persist a **versioned resolution snapshot**, preserving project, TFM, RID,
  package version, dependency edges and diagnostics.
- Record controlling references and available version constraints, including
  central package management where supported. Report ambiguous or missing
  controls as unknown.
- Build `compare_dependency_resolutions` over two supplied snapshots: added,
  removed and changed packages and edges, plus restore outcomes and warnings.
- Make external or skipped projects explicit in coverage.

**Done when:** a fixture with multiple targets and transitive paths produces an
accurate, reproducible diff; incomplete graphs are visibly marked.

### Phase 2 — Shipping inspection

- Implement `inspect_shipping_artifacts` against an **existing**, explicitly
  selected publish output.
- Inspect `.deps.json`, runtime configuration and published files; record TFM,
  RID, deployment mode and evidence provenance.
- Report distinctions such as shipped, framework-provided, absent from
  inspected output, and unknown. Don't equate absence from one output with
  absence from every deployment.

**Done when:** framework-dependent and self-contained fixtures distinguish
packaged assemblies from framework-provided and build-only dependencies, while
missing artifacts remain unknown.

### Phase 3 — Remediation candidates

- Implement `find_remediating_parent_versions` using controlling paths,
  available candidate metadata and advisory ranges.
- Compare candidate restore results, showing graph changes, conflicts, warnings
  and affected targets.
- Include direct overrides as alternatives, not automatic recommendations.
  Treat "lowest" as **lowest tested**, unless candidate coverage proves
  otherwise.
- Prefer fixes that preserve the TFM and avoid overrides and unnecessary
  changes, but expose trade-offs rather than hiding them behind one score.

**Done when:** fixtures demonstrate a parent upgrade removing a vulnerable
transitive dependency, an ineffective parent upgrade, an override alternative
and a restore conflict.

### Phase 4 — Solution-level plan and package skills

Group validated candidates by the references they change, deduplicate shared
changes and show which advisories each candidate resolves, introduces or leaves
unknown. Expand [PackageSkillWriter.cs](src/DepGraph.Core/Functions/Knowledge/PackageSkillWriter.cs)
to present the evidence, candidates and verification steps in the proposed
package-skill shape.

### Phase 5 — Richer risk and verification

Add incrementally:

- Advisory-to-API mapping and observed usage, with explicit confidence; no
  source match must not mean "unreachable."
- Mechanical API/dependency diffs, then repository-specific and domain checks.
- Evidence-backed release-train relationships, rather than assuming matching
  version numbers imply compatibility.
- A verification-hook registry for EF, Identity, OIDC, tooling and deployment
  checks, initially as **suggestions**, with execution requiring approval.

## Guardrails

Restore and publish can execute repository build logic, access feeds and write
files. Candidate simulation should therefore be explicit, bounded and isolated
from the working tree; compare existing snapshots first where possible.
Findings should always retain **scope, provenance, freshness, coverage and
unknowns**, and a suggested upgrade should never be labelled fixed until
validated.

**Recommended first slice:** implement snapshot comparison and shipping
inspection, then use those results to validate parent candidates. That gives the
three proposed tools a shared evidence contract without requiring reachability
or automated remediation up front.
