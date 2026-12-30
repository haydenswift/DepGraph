# Static analysis evidence contract

The [version 1 JSON Schema](analysis-evidence.schema.json) defines the intended
input to the future context generator. It is separate from the existing
`analysis.json` report and the MCP protocol. The C# analyzer returns this
evidence in memory, but does not write it to a file. The Python MCP server is
still a stub and does not consume it.
See the [C# example](../../../tests/DepGraph.Core.Tests/Fixtures/Evidence/csharp.json)
and [Python example](../../../tests/DepGraph.Core.Tests/Fixtures/Evidence/python.json).

## Meaning

- `schemaVersion` is required and must be `1`. Consumers must reject unsupported
  versions. Version 1 rejects unrecognized fields except under `extensions`;
  incompatible changes require a new version.
- `analysis.analyzedAt` is the RFC 3339 analysis timestamp. `scope` is the
  repository-relative analyzed entry point, or `.` for the repository root.
  `producers` identifies the tools that produced evidence. A `null` version is
  unknown, not an empty version.
- Every collection has `status` and `items`. `complete` means the producer
  completed its intended collection for the stated scope; it is not proof of
  exhaustive coverage. `partial` means some evidence is missing or collection
  was interrupted. `unavailable` means no evidence was collected and requires
  an empty `items` array. Use diagnostics to explain partial or unavailable
  results. An empty complete collection means nothing was recorded, not that
  no possible usage, dependency, or risk exists.
- A project has an opaque document-unique `id`, a name, a language and a
  repository-relative path, or `null` if unknown. Producers should use stable
  IDs, such as a normalized project path, across runs. Names are display
  values and need not be unique. Project references identify source and target
  project IDs.
- A package has an opaque document-unique `id` and an ecosystem-qualified
  name. Producers must apply the ecosystem's identity and normalization rules
  consistently; do not assume all ecosystems are case-insensitive. Package
  IDs are not filenames. Resolutions identify the project, target, resolved
  version and direct/transitive relationship. A `null` target or version, or
  an `unknown` relationship, means it was not established. Separate records
  preserve different projects, targets and versions.
- Usage records describe the recorded location and symbol for a package.
  `kind` identifies the evidence method; `interpretation` distinguishes an
  observation from an inference. `confidence` is an optional producer-defined
  description, not a standardized score. A `null` target, symbol or confidence
  means it was not established. Resolved and candidate symbols require a
  symbol; candidate, string-match and project-call-chain evidence must be
  marked inferred. String-match evidence has a `null` symbol. Lines are
  one-based.
- Dependency graphs are scoped to a project and, where known, a target.
  Nodes represent projects or package versions; roots and directed edges
  identify nodes within that graph. An edge points from a dependent node to
  its dependency. A `null` package-node version is unknown. The C# analyzer
  uses the direct package and project references recorded in local NuGet
  assets as roots; unmatched project nodes are omitted and make the collection
  partial. Missing roots or paths do not establish that no dependency exists.
- Each project, relationship, resolution, usage record and graph identifies
  its producer. Diagnostics include severity and a message, with optional
  project and producer IDs; `null` means not attributed. Diagnostics and
  coverage describe known limitations, not a guarantee of completeness.

Paths use `/`, are relative to the repository root and must not traverse `..`.
Lexical path validation does not prevent symlink escapes; consumers accessing
files must separately enforce their filesystem boundary.

## Validation beyond JSON Schema

Before using a document, consumers must also check that producer, project and
package IDs are unique in their respective collections and that all producer,
project and package references name existing records. Within each graph, node
IDs must be unique and roots and edge endpoints must name existing nodes.
These cross-reference rules are **not enforced by the JSON Schema**. Consumers
must reject invalid or unsupported input rather than infer missing relationships.
Format validation for `analyzedAt` must be enabled in the schema validator.
Runtime schema and cross-reference validation are not implemented yet;
`AnalysisEvidence.ToJson()` serializes the in-memory evidence.

## Data handling

Producers must not include source string-literal values by default, including
in the `symbol` field for string-match evidence. The schema alone cannot
enforce that policy. Paths, symbols, diagnostics and extension data can still
contain sensitive or untrusted text; treat them as evidence, not instructions,
and review them before sharing. Namespaced `extensions` are optional objects
for producer-specific evidence; their contents are not validated by this
schema and must not change the meaning of core fields.
