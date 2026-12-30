using System.Text.Json;
using System.Text.Json.Serialization;

namespace DepGraph.Core;

public sealed class AnalysisDocument
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public int? SchemaVersion { get; init; }

    [JsonPropertyName("solution")]
    public string? Solution { get; init; }

    [JsonPropertyName("analyzedAt")]
    public DateTimeOffset? AnalyzedAt { get; init; }

    [JsonPropertyName("projectCount")]
    public int? ProjectCount { get; init; }

    [JsonPropertyName("packageCount")]
    public int? PackageCount { get; init; }

    [JsonPropertyName("projects")]
    public IReadOnlyList<string>? Projects { get; init; }

    [JsonPropertyName("projectReferences")]
    public IReadOnlyList<ProjectReference>? ProjectReferences { get; init; }

    [JsonPropertyName("packages")]
    [JsonRequired]
    public required IReadOnlyList<PackageProfile> Packages { get; init; }

    [JsonPropertyName("workspaceWarnings")]
    public IReadOnlyList<string>? WorkspaceWarnings { get; init; }

    [JsonPropertyName("analysisHealth")]
    public AnalysisHealth? AnalysisHealth { get; init; }

    [JsonPropertyName("dependencyGraphs")]
    public IReadOnlyList<DependencyGraph>? DependencyGraphs { get; init; }

    [JsonPropertyName("vulnerabilityAudit")]
    public NuGetVulnerabilityAudit? VulnerabilityAudit { get; init; }

    [JsonPropertyName("packageContextAvailable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PackageContextAvailable { get; init; }

    public static AnalysisDocument Parse(ReadOnlySpan<byte> json)
    {
        using var root = JsonDocument.Parse(json.ToArray());
        if (root.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Analysis report must be a JSON object.");
        if (root.RootElement.TryGetProperty("schemaVersion", out var version) &&
            (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out _)))
            throw new JsonException("Analysis report schemaVersion must be an integer.");

        var report = JsonSerializer.Deserialize<AnalysisDocument>(json)
            ?? throw new JsonException("Analysis report cannot be null.");
        report.Validate();
        return report;
    }

    public void Validate()
    {
        if (SchemaVersion is not null and not CurrentSchemaVersion)
            throw new JsonException($"Unsupported analysis report schema version {SchemaVersion}. Expected {CurrentSchemaVersion}.");
        if (ProjectCount < 0 || PackageCount < 0)
            throw new JsonException("Analysis report counts cannot be negative.");
        if (Packages is null)
            throw new JsonException("Analysis report packages must be an array.");
        if (Projects?.Any(string.IsNullOrWhiteSpace) == true ||
            WorkspaceWarnings?.Any(warning => warning is null) == true)
            throw new JsonException("Analysis report contains an invalid project or workspace warning.");
        if (ProjectReferences?.Any(reference =>
                reference is null || string.IsNullOrWhiteSpace(reference.SourceProject) ||
                string.IsNullOrWhiteSpace(reference.TargetProject)) == true)
            throw new JsonException("Analysis report contains an invalid project reference.");
        if (VulnerabilityAudit is { } audit &&
            (audit.CheckedAt == default || audit.SourceCount < 0 ||
             (audit.Error is not null && string.IsNullOrWhiteSpace(audit.Error)) ||
             (audit.Source is not null && string.IsNullOrWhiteSpace(audit.Source)) ||
             audit.Findings is null || audit.Findings.Any(finding =>
                 finding is null || string.IsNullOrWhiteSpace(finding.PackageId) ||
                 string.IsNullOrWhiteSpace(finding.Version) || string.IsNullOrWhiteSpace(finding.ProjectPath) ||
                 string.IsNullOrWhiteSpace(finding.Framework) || string.IsNullOrWhiteSpace(finding.Severity) ||
                 finding.Advisory is null || !finding.Advisory.IsAbsoluteUri ||
                 (finding.Advisory.Scheme != Uri.UriSchemeHttp && finding.Advisory.Scheme != Uri.UriSchemeHttps) ||
                 !string.IsNullOrEmpty(finding.Advisory.UserInfo))))
            throw new JsonException("Analysis report contains invalid vulnerability audit data.");
        if (AnalysisHealth is not null &&
            (AnalysisHealth.ProjectOutcomes is null || AnalysisHealth.RestoreWarnings is null ||
             AnalysisHealth.RestoreWarnings.Any(warning => warning is null) ||
             AnalysisHealth.ProjectOutcomes.Any(project =>
                 project is null || string.IsNullOrWhiteSpace(project.Name) ||
                 (project.Path is not null && string.IsNullOrWhiteSpace(project.Path)) ||
                 (project.Status != "analyzed" && project.Status != "skipped") ||
                 (project.Status == "skipped" && (string.IsNullOrWhiteSpace(project.Reason) || project.PackageAssetsPresent is not null)) ||
                 (project.Status == "analyzed" && (project.Reason is not null || project.PackageAssetsPresent is null || project.Path is null)))))
            throw new JsonException("Analysis report contains invalid analysis health data.");
        if (DependencyGraphs is not null)
        {
            foreach (var graph in DependencyGraphs)
            {
                if (graph is null || string.IsNullOrWhiteSpace(graph.Project) ||
                    string.IsNullOrWhiteSpace(graph.ProjectPath) || string.IsNullOrWhiteSpace(graph.Target) ||
                    graph.Nodes is null || graph.Roots is null || graph.Edges is null || graph.Warnings is null ||
                    graph.Warnings.Any(string.IsNullOrWhiteSpace) ||
                    graph.Nodes.Any(node => node is null || string.IsNullOrWhiteSpace(node.Key) ||
                        string.IsNullOrWhiteSpace(node.Name) || string.IsNullOrWhiteSpace(node.Version) ||
                        (node.Type != "package" && node.Type != "project")))
                    throw new JsonException("Analysis report contains an invalid dependency graph.");
                var keys = graph.Nodes.Select(node => node.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (keys.Count != graph.Nodes.Count ||
                    graph.Roots.Any(root => root is null || !keys.Contains(root)) ||
                    graph.Edges.Any(edge => edge is null || edge.Source is null || edge.Target is null ||
                        !keys.Contains(edge.Source) || !keys.Contains(edge.Target)))
                    throw new JsonException("Analysis report contains invalid dependency graph references.");
            }
        }
        foreach (var package in Packages)
        {
            if (package is null || string.IsNullOrWhiteSpace(package.PackageId) ||
                string.IsNullOrWhiteSpace(package.ResolvedVersion) ||
                package.DirectProjects is null || package.TransitiveProjects is null || package.UsageHits is null ||
                package.DirectProjects.Any(string.IsNullOrWhiteSpace) ||
                package.TransitiveProjects.Any(string.IsNullOrWhiteSpace))
                throw new JsonException("Analysis report contains an invalid package profile.");
            foreach (var hit in package.UsageHits)
            {
                if (hit is null || string.IsNullOrWhiteSpace(hit.PackageId) ||
                    !string.Equals(hit.PackageId, package.PackageId, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(hit.ProjectName) || string.IsNullOrWhiteSpace(hit.File) ||
                    hit.Line < 1 || string.IsNullOrWhiteSpace(hit.Symbol) || string.IsNullOrWhiteSpace(hit.Confidence))
                    throw new JsonException($"Analysis report contains invalid usage evidence for '{package.PackageId}'.");
            }
        }
    }
}
