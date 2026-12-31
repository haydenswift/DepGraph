namespace DepGraph.Core;

internal sealed record ResolutionSnapshot(
    int SchemaVersion,
    DateTimeOffset AnalyzedAt,
    string Scope,
    string Coverage,
    string RestoreStatus,
    int RestoreExitCode,
    IReadOnlyList<string> RestoreWarnings,
    IReadOnlyList<EvidenceDiagnostic> Diagnostics,
    IReadOnlyList<ResolutionSnapshotProjectReference> ProjectReferences,
    IReadOnlyList<ResolutionSnapshotGraph> Graphs);

internal sealed record ResolutionSnapshotProjectReference(
    string SourceProject, string? TargetProject, string? TargetName, string Analysis);

internal sealed record ResolutionSnapshotGraph(
    string Project,
    string TargetFramework,
    string? RuntimeIdentifier,
    string Status,
    IReadOnlyList<ResolutionSnapshotNode> Nodes,
    IReadOnlyList<string> Roots,
    IReadOnlyList<ResolutionSnapshotEdge> Edges,
    IReadOnlyList<string> Warnings);

internal sealed record ResolutionSnapshotNode(
    string Id,
    string Kind,
    string Name,
    string Version,
    string? ProjectPath,
    string? ProjectAnalysis,
    string? DirectConstraint,
    string? VersionManagement);

internal sealed record ResolutionSnapshotEdge(string Source, string Target, string? Constraint);
