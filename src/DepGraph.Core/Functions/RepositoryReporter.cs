using System.Text;
using System.Text.Json;

namespace DepGraph.Core;

public sealed class RepositoryReporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public Task<string> GenerateAsync(
        string rootDirectory,
        string? packageId,
        string format)
    {
        var normalizedFormat = format.Trim().ToLowerInvariant();
        if (normalizedFormat is not ("text" or "json" or "html"))
            throw new ArgumentException("Output format must be 'text', 'json', or 'html'.", nameof(format));

        var paths = DepGraphPaths.FromRepository(rootDirectory);
        var analysis = ReadAnalysis(paths);
        var packages = analysis.Packages;

        var selected = packages;
        if (!string.IsNullOrWhiteSpace(packageId))
        {
            selected = packages
                .Where(package => package.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (normalizedFormat == "json")
            return Task.FromResult(GenerateJson(analysis, selected));

        if (normalizedFormat == "html")
        {
            var outputPath = Path.Combine(paths.ReportsDirectory, "dependency-graph.html");
            File.WriteAllText(outputPath, HtmlReportRenderer.Render(GenerateGraphJson(analysis, selected)));
            return Task.FromResult(outputPath);
        }

        return Task.FromResult(GenerateText(analysis, selected, packageId));
    }

    public string GenerateGraphData(string rootDirectory)
    {
        var analysis = ReadAnalysis(DepGraphPaths.FromRepository(rootDirectory));
        return GenerateGraphJson(analysis, analysis.Packages);
    }

    private static AnalysisDocument ReadAnalysis(DepGraphPaths paths)
    {
        var reportPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
        if (!File.Exists(reportPath))
            throw new FileNotFoundException(
                "Analysis report not found. Run 'depgraph analyze' first.",
                reportPath);
        return AnalysisDocument.Parse(File.ReadAllBytes(reportPath));
    }

    private static string GenerateJson(AnalysisDocument analysis, IReadOnlyList<PackageProfile> packages)
    {
        var result = new
        {
            schemaVersion = analysis.SchemaVersion ?? AnalysisDocument.CurrentSchemaVersion,
            solution = analysis.Solution,
            analyzedAt = analysis.AnalyzedAt,
            projectCount = analysis.ProjectCount,
            packageCount = packages.Count,
            workspaceWarnings = analysis.WorkspaceWarnings,
            analysisHealth = analysis.AnalysisHealth,
            packages
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    private static string GenerateText(
        AnalysisDocument analysis,
        IReadOnlyList<PackageProfile> packages,
        string? packageId)
    {
        var builder = new StringBuilder();
        var solution = analysis.Solution;
        var analyzedAt = analysis.AnalyzedAt;

        builder.AppendLine("DepGraph dependency report");
        if (!string.IsNullOrWhiteSpace(solution))
            builder.AppendLine($"Solution: {solution}");
        if (analyzedAt is not null)
            builder.AppendLine($"Analyzed: {analyzedAt:O}");
        foreach (var warning in analysis.WorkspaceWarnings ?? [])
            builder.AppendLine($"Warning: {warning}");
        foreach (var warning in analysis.AnalysisHealth?.RestoreWarnings ?? [])
            builder.AppendLine($"Restore warning: {warning}");

        if (!string.IsNullOrWhiteSpace(packageId) && packages.Count == 0)
        {
            builder.AppendLine();
            builder.AppendLine($"Package '{packageId}' was not found.");
            return builder.ToString().TrimEnd();
        }

        builder.AppendLine($"Packages: {packages.Count}");

        foreach (var package in packages)
        {
            builder.AppendLine();
            builder.AppendLine($"{package.PackageId} {package.ResolvedVersion}");
            builder.AppendLine($"  Direct projects: {FormatProjects(package.DirectProjects)}");
            builder.AppendLine($"  Transitive projects: {FormatProjects(package.TransitiveProjects)}");
            builder.AppendLine($"  Usage sites: {package.UsageHits.Count}");

            foreach (var hit in package.UsageHits)
            {
                builder.AppendLine(
                    $"    - {hit.ProjectName}/{hit.File}:{hit.Line} - {hit.Symbol} ({hit.Confidence})");
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string GenerateGraphJson(
        AnalysisDocument analysis,
        IReadOnlyList<PackageProfile> packages)
    {
        var recordedProjects = analysis.Projects ?? Enumerable.Empty<string>();
        var referenceProjects = (analysis.ProjectReferences ?? Enumerable.Empty<ProjectReference>())
            .SelectMany(reference => new[] { reference.SourceProject, reference.TargetProject });
        var projectNames = packages
            .SelectMany(package => package.DirectProjects
                .Concat(package.TransitiveProjects)
                .Concat(package.UsageHits.Select(hit => hit.ProjectName)))
            .Concat(recordedProjects)
            .Concat(referenceProjects)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var projectNodes = projectNames.Select(name => new
        {
            id = $"project:{name}",
            packageId = (string?)null,
            version = (string?)null,
            label = name,
            type = "project"
        });
        var packageNodes = packages.Select(package => new
        {
            id = $"package:{package.PackageId}",
            packageId = (string?)package.PackageId,
            version = (string?)package.ResolvedVersion,
            label = $"{package.PackageId} {package.ResolvedVersion}",
            type = "package"
        });
        var graphNodes = projectNodes.Concat(packageNodes).ToArray();

        var graphEdges = packages
            .SelectMany(package => package.DirectProjects
                .Select(project => new
                {
                    source = $"project:{project}",
                    target = $"package:{package.PackageId}",
                    kind = "direct",
                    label = "Direct"
                })
                .Concat(package.TransitiveProjects.Select(project => new
                {
                    source = $"project:{project}",
                    target = $"package:{package.PackageId}",
                    kind = "transitive",
                    label = "Transitive"
                })))
            .DistinctBy(edge => $"{edge.source}|{edge.target}|{edge.kind}")
            .ToArray();

        var graphEvidence = packages
            .SelectMany(package => package.UsageHits.Select(hit => new
            {
                packageId = package.PackageId,
                projectName = hit.ProjectName,
                file = hit.File,
                line = hit.Line,
                symbol = hit.Symbol,
                confidence = hit.Confidence,
                isDirect = hit.IsDirect
            }))
            .ToArray();

        var architectureEdges = (analysis.ProjectReferences ?? Enumerable.Empty<ProjectReference>())
                    .Select(reference => new
                    {
                        source = $"project:{reference.SourceProject}",
                        target = $"project:{reference.TargetProject}",
                        kind = "project-reference",
                        label = "Project reference"
                    })
                    .DistinctBy(edge => $"{edge.source}|{edge.target}")
                    .ToArray();

        var solution = analysis.Solution ?? "";
        var analyzedAt = analysis.AnalyzedAt?.ToString("O") ?? "";

        var graphJson = JsonSerializer.Serialize(
            new
            {
                nodes = graphNodes,
                schemaVersion = AnalysisDocument.CurrentSchemaVersion,
                workspaceWarnings = analysis.WorkspaceWarnings ?? [],
                workspaceWarningsAvailable = analysis.WorkspaceWarnings is not null,
                analysisHealth = analysis.AnalysisHealth,
                edges = graphEdges,
                architectureEdges,
                evidence = graphEvidence,
                solution,
                analyzedAt,
                architectureAvailable = analysis.ProjectReferences is not null,
                packages = packages.Select(package => new
                {
                    packageId = package.PackageId,
                    version = package.ResolvedVersion,
                    directProjects = package.DirectProjects,
                    transitiveProjects = package.TransitiveProjects
                })
            },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
            .Replace("</", "<\\/", StringComparison.Ordinal);

        return graphJson;
    }

    private static string FormatProjects(IReadOnlyList<string> projects) =>
        projects.Count == 0 ? "None" : string.Join(", ", projects);
}
