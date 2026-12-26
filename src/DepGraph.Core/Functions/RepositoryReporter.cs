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
        if (normalizedFormat is not ("text" or "json"))
            throw new ArgumentException("Output format must be 'text' or 'json'.", nameof(format));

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

        return Task.FromResult(normalizedFormat == "json"
            ? GenerateJson(root, selected)
            : GenerateText(root, selected, packageId));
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

    private static string FormatProjects(IReadOnlyList<string> projects) =>
        projects.Count == 0 ? "None" : string.Join(", ", projects);
}
