using System.Text.Json;
using System.Text.Json.Serialization;

namespace DepGraph.Core;

public sealed record EvidenceCollection<T>(string Status, IReadOnlyList<T> Items);

public sealed record EvidenceProducer(string Id, string Name, string? Version);
public sealed record EvidenceAnalysis(DateTimeOffset AnalyzedAt, string Scope, IReadOnlyList<EvidenceProducer> Producers);
public sealed record EvidenceProject(string Id, string Name, string? Path, string Language, string ProducerId);
public sealed record EvidenceProjectReference(string SourceProjectId, string TargetProjectId, string ProducerId);
public sealed record EvidenceResolution(string ProjectId, string? Target, string? Version, string Relationship, string ProducerId);
public sealed record EvidenceUsage(
    string ProjectId, string? Target, string File, int Line, string? Symbol, string Kind,
    string Interpretation, string? Confidence, string ProducerId);
public sealed record EvidencePackage(
    string Id, string Ecosystem, string Name, EvidenceCollection<EvidenceResolution> Resolutions,
    EvidenceCollection<EvidenceUsage> Usage);
public sealed record EvidenceDiagnostic(string Severity, string Message, string? ProjectId, string? ProducerId);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(EvidenceProjectNode), "project")]
[JsonDerivedType(typeof(EvidencePackageNode), "package")]
public abstract record EvidenceNode(string Id);
public sealed record EvidenceProjectNode(string Id, string ProjectId) : EvidenceNode(Id);
public sealed record EvidencePackageNode(string Id, string PackageId, string? Version) : EvidenceNode(Id);
public sealed record EvidenceEdge(string Source, string Target);
public sealed record EvidenceDependencyGraph(
    string ProjectId, string? Target, string ProducerId, IReadOnlyList<EvidenceNode> Nodes,
    IReadOnlyList<string> Roots, IReadOnlyList<EvidenceEdge> Edges);

public sealed record AnalysisEvidence(
    int SchemaVersion,
    EvidenceAnalysis Analysis,
    EvidenceCollection<EvidenceProject> Projects,
    EvidenceCollection<EvidenceProjectReference> ProjectReferences,
    EvidenceCollection<EvidencePackage> Packages,
    EvidenceCollection<EvidenceDependencyGraph> DependencyGraphs,
    IReadOnlyList<EvidenceDiagnostic> Diagnostics)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [JsonIgnore]
    internal ResolutionSnapshot? ResolutionSnapshot { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
