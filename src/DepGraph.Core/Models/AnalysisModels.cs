using System.Text.Json.Serialization;

namespace DepGraph.Core;

public sealed record UsageHit(
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] string ProjectName,
    [property: JsonRequired] string File,
    [property: JsonRequired] int Line,
    [property: JsonRequired] string Symbol,
    [property: JsonRequired] string Confidence,
    [property: JsonRequired] bool IsDirect);

public sealed record PackageProfile(
    [property: JsonRequired] string PackageId,
    [property: JsonRequired] string ResolvedVersion,
    [property: JsonRequired] IReadOnlyList<string> DirectProjects,
    [property: JsonRequired] IReadOnlyList<string> TransitiveProjects,
    [property: JsonRequired] IReadOnlyList<UsageHit> UsageHits);

public sealed record AnalysisResult(
    int ProjectCount,
    int PackageCount,
    IReadOnlyList<PackageProfile> Packages,
    IReadOnlyList<string> WorkspaceWarnings,
    string SolutionPath,
    IReadOnlyList<string>? RestoreWarnings = null);

public sealed record ProjectReference(
    [property: JsonRequired] string SourceProject,
    [property: JsonRequired] string TargetProject);

public sealed record ProjectAnalysisOutcome(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string? Path,
    [property: JsonRequired] string Status,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] bool? PackageAssetsPresent);

public sealed record AnalysisHealth(
    [property: JsonRequired] IReadOnlyList<ProjectAnalysisOutcome> ProjectOutcomes,
    [property: JsonRequired] IReadOnlyList<string> RestoreWarnings);
