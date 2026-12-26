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
        var reportPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
        if (!File.Exists(reportPath))
            throw new FileNotFoundException(
                "Analysis report not found. Run 'depgraph analyze' first.",
                reportPath);

        using var document = JsonDocument.Parse(File.ReadAllBytes(reportPath));
        var root = document.RootElement;

        var packages = JsonSerializer.Deserialize<IReadOnlyList<PackageProfile>>(
            root.GetProperty("packages").GetRawText(),
            JsonOptions) ?? [];

        var selected = packages;
        if (!string.IsNullOrWhiteSpace(packageId))
        {
            selected = packages
                .Where(package => package.PackageId.Equals(packageId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (normalizedFormat == "json")
            return Task.FromResult(GenerateJson(root, selected));

        if (normalizedFormat == "html")
        {
            var outputPath = Path.Combine(paths.ReportsDirectory, "dependency-graph.html");
            File.WriteAllText(outputPath, GenerateHtml(root, selected));
            return Task.FromResult(outputPath);
        }

        return Task.FromResult(GenerateText(root, selected, packageId));
    }

    private static string GenerateJson(JsonElement root, IReadOnlyList<PackageProfile> packages)
    {
        var result = new
        {
            schemaVersion = root.TryGetProperty("schemaVersion", out var schemaVersion)
                ? schemaVersion.GetInt32()
                : 1,
            solution = root.TryGetProperty("solution", out var solution)
                ? solution.GetString()
                : null,
            analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAt)
                ? analyzedAt.GetString()
                : null,
            projectCount = root.TryGetProperty("projectCount", out var projectCount)
                ? projectCount.GetInt32()
                : 0,
            packageCount = packages.Count,
            packages
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    private static string GenerateText(
        JsonElement root,
        IReadOnlyList<PackageProfile> packages,
        string? packageId)
    {
        var builder = new StringBuilder();
        var solution = root.TryGetProperty("solution", out var solutionElement)
            ? solutionElement.GetString()
            : null;
        var analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAtElement)
            ? analyzedAtElement.GetString()
            : null;

        builder.AppendLine("DepGraph dependency report");
        if (!string.IsNullOrWhiteSpace(solution))
            builder.AppendLine($"Solution: {solution}");
        if (!string.IsNullOrWhiteSpace(analyzedAt))
            builder.AppendLine($"Analyzed: {analyzedAt}");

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

    private static string GenerateHtml(
        JsonElement root,
        IReadOnlyList<PackageProfile> packages)
    {
        var recordedProjects = root.TryGetProperty("projects", out var projectsElement)
            ? projectsElement.EnumerateArray().Select(project => project.GetString()
                ?? throw new JsonException("Project name cannot be null."))
            : Enumerable.Empty<string>();
        var referenceProjects = root.TryGetProperty("projectReferences", out var referencesElement)
            ? referencesElement.EnumerateArray().SelectMany(reference => new[]
            {
                reference.GetProperty("SourceProject").GetString()
                    ?? throw new JsonException("Project reference source cannot be null."),
                reference.GetProperty("TargetProject").GetString()
                    ?? throw new JsonException("Project reference target cannot be null.")
            })
            : Enumerable.Empty<string>();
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

        var architectureEdges = root.TryGetProperty("projectReferences", out var referenceElement)
            && referenceElement.ValueKind == JsonValueKind.Array
                ? referenceElement.EnumerateArray()
                    .Select(reference => new
                    {
                        source = $"project:{reference.GetProperty("SourceProject").GetString()}",
                        target = $"project:{reference.GetProperty("TargetProject").GetString()}",
                        kind = "project-reference",
                        label = "Project reference"
                    })
                    .DistinctBy(edge => $"{edge.source}|{edge.target}")
                    .ToArray()
                : [];

        var solution = root.TryGetProperty("solution", out var solutionElement)
            ? solutionElement.GetString() ?? ""
            : "";
        var analyzedAt = root.TryGetProperty("analyzedAt", out var analyzedAtElement)
            ? analyzedAtElement.GetString() ?? ""
            : "";

        var graphJson = JsonSerializer.Serialize(
            new
            {
                nodes = graphNodes,
                edges = graphEdges,
                architectureEdges,
                evidence = graphEvidence,
                solution,
                analyzedAt,
                architectureAvailable = root.TryGetProperty("projectReferences", out _),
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

        return HtmlReportRenderer.Render(graphJson);
    }

    private static string FormatProjects(IReadOnlyList<string> projects) =>
        projects.Count == 0 ? "None" : string.Join(", ", projects);
}
