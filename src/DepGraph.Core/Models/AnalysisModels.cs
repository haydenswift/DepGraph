namespace DepGraph.Core;

public sealed record UsageHit(
    string PackageId,
    string ProjectName,
    string File,
    int Line,
    string Symbol,
    string Confidence,
    bool IsDirect);

public sealed record PackageProfile(
    string PackageId,
    string ResolvedVersion,
    IReadOnlyList<string> DirectProjects,
    IReadOnlyList<string> TransitiveProjects,
    IReadOnlyList<UsageHit> UsageHits);

public sealed record AnalysisResult(
    int ProjectCount,
    int PackageCount,
    IReadOnlyList<PackageProfile> Packages,
    IReadOnlyList<string> WorkspaceWarnings,
    string SolutionPath);

public sealed record ProjectReference(
    string SourceProject,
    string TargetProject);
