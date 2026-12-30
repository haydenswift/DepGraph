using System.Text.Json;

namespace DepGraph.Core;

public sealed class RepositoryAnalyzer
{
    private readonly ISourceAnalyzer _sourceAnalyzer;

    public RepositoryAnalyzer() : this(new CSharpAnalyzer())
    {
    }

    internal RepositoryAnalyzer(ISourceAnalyzer sourceAnalyzer)
    {
        _sourceAnalyzer = sourceAnalyzer;
    }

    public Task<AnalysisResult> AnalyzeAsync(
        string rootDirectory, string? solutionPath, bool incremental) =>
        AnalyzeAsync(rootDirectory, solutionPath, incremental, null);

    public async Task<AnalysisResult> AnalyzeAsync(
        string rootDirectory, string? solutionPath, bool incremental, Action<string>? progress)
    {
        if (incremental)
        {
            throw new NotSupportedException("Incremental analysis is not implemented.");
        }
            
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        var evidence = await _sourceAnalyzer.AnalyzeAsync(paths.RootDirectory, solutionPath, progress);
        PackageSkillWriter.ValidateEvidence(evidence);
        progress?.Invoke("Checking resolved NuGet packages against the local OSV dataset...");
        var audit = await OsvAuditCollector.CheckAsync(paths.RootDirectory, evidence);
        if (audit.Error is not null)
            progress?.Invoke($"Local OSV check incomplete: {audit.Error}");
        var report = LegacyReportBuilder.Build(evidence, paths.RootDirectory, audit);
        var skillWriter = new PackageSkillWriter();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var solutions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in evidence.Packages.Items)
        {
            var destination = await skillWriter.ValidateDestinationAsync(paths, package);
            if (!destinations.Add(destination))
                throw new InvalidDataException($"Multiple packages map to the same skill path: {destination}");
            var solution = await skillWriter.ValidateSolutionDestinationAsync(paths, package.Ecosystem);
            solutions.TryAdd(solution, package.Ecosystem);
        }
        foreach (var ecosystem in solutions.Values)
            await skillWriter.WriteValidatedSolutionAsync(paths, evidence, ecosystem);
        foreach (var package in evidence.Packages.Items)
        {
            await skillWriter.WriteValidatedAsync(paths, evidence, package);
        }

        Directory.CreateDirectory(paths.ReportsDirectory);
        var reportPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
        var temporaryPath = Path.Combine(paths.ReportsDirectory, $".analysis-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath,
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, reportPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }

        progress?.Invoke("Analysis report and package skills written. Full context bundles are not yet available.");
        return new AnalysisResult(report.ProjectCount!.Value, report.Packages.Count, report.Packages,
            report.WorkspaceWarnings!, Path.GetFullPath(evidence.Analysis.Scope, paths.RootDirectory));
    }
}
