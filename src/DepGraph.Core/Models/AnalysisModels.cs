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

public sealed record DependencyNode(
    [property: JsonRequired] string Key,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Version,
    [property: JsonRequired] string Type);

public sealed record DependencyEdge(
    [property: JsonRequired] string Source,
    [property: JsonRequired] string Target)
{
    [JsonIgnore]
    internal string? Constraint { get; init; }
}

public sealed record DependencyGraph(
    [property: JsonRequired] string Project,
    [property: JsonRequired] string ProjectPath,
    [property: JsonRequired] string Target,
    [property: JsonRequired] IReadOnlyList<DependencyNode> Nodes,
    [property: JsonRequired] IReadOnlyList<string> Roots,
    [property: JsonRequired] IReadOnlyList<DependencyEdge> Edges,
    [property: JsonRequired] IReadOnlyList<string> Warnings)
{
    [JsonIgnore]
    internal IReadOnlyDictionary<string, DirectPackageConstraint> DirectConstraints { get; init; } =
        new Dictionary<string, DirectPackageConstraint>(StringComparer.OrdinalIgnoreCase);
}

internal sealed record DirectPackageConstraint(string? Version, string Management);
