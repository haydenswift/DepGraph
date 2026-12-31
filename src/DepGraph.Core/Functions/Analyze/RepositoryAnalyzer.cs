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
        var privacy = await PrivacySettings.ReadAsync(paths.RootDirectory);
        if (!privacy.ResolutionSnapshotsEnabled)
            progress?.Invoke("Resolution snapshot writing is disabled; existing snapshots were not updated and may be stale.");
        AnalysisEvidence evidence;
        try
        {
            evidence = await _sourceAnalyzer.AnalyzeAsync(paths.RootDirectory, solutionPath, progress);
        }
        catch (RestoreFailedException error)
        {
            if (!privacy.ResolutionSnapshotsEnabled)
                throw;
            var failurePath = Path.Combine(paths.ReportsDirectory, "failed-resolution-snapshot.json");
            ValidateSnapshotPath(paths, failurePath);
            Directory.CreateDirectory(paths.ReportsDirectory);
            ValidateSnapshotPath(paths, failurePath);
            var scope = Path.GetRelativePath(paths.RootDirectory, error.SolutionPath).Replace('\\', '/');
            var failure = new ResolutionSnapshot(1, DateTimeOffset.UtcNow, scope, "unavailable", "failed", error.ExitCode,
                error.Warnings, [new("error", error.Message, null, "nuget-assets")], [], []);
            await WriteJsonAsync(failurePath, failure, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            });
            progress?.Invoke("Restore failed; a failure snapshot was written to .depgraph/reports/failed-resolution-snapshot.json.");
            throw;
        }
        PackageSkillWriter.ValidateEvidence(evidence);
        progress?.Invoke("Checking resolved NuGet packages against the local OSV dataset...");
        var audit = await OsvAuditCollector.CheckAsync(paths.RootDirectory, evidence);
        if (audit.Error is not null)
            progress?.Invoke($"Local OSV check incomplete: {audit.Error}");
        var report = LegacyReportBuilder.Build(evidence, paths.RootDirectory, audit);
        var snapshotPath = Path.Combine(paths.ReportsDirectory, "resolution-snapshot.json");
        if (privacy.ResolutionSnapshotsEnabled && evidence.ResolutionSnapshot is not null)
            ValidateSnapshotPath(paths, snapshotPath);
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
        if (privacy.ResolutionSnapshotsEnabled && evidence.ResolutionSnapshot is not null)
        {
            ValidateSnapshotPath(paths, snapshotPath);
            await WriteJsonAsync(snapshotPath, evidence.ResolutionSnapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                WriteIndented = true
            });
        }
        var reportPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
        await WriteJsonAsync(reportPath, report, new JsonSerializerOptions { WriteIndented = true });

        progress?.Invoke("Analysis report and package skills written. Full context bundles are not yet available.");
        return new AnalysisResult(report.ProjectCount!.Value, report.Packages.Count, report.Packages,
            report.WorkspaceWarnings!, Path.GetFullPath(evidence.Analysis.Scope, paths.RootDirectory));
    }

    private static async Task WriteJsonAsync<T>(string destination, T value, JsonSerializerOptions options)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(destination)!, $".analysis-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(value, options));
            File.Move(temporaryPath, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void ValidateSnapshotPath(DepGraphPaths paths, string snapshotPath)
    {
        foreach (var path in new[] { paths.StateDirectory, paths.ReportsDirectory, snapshotPath })
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Resolution snapshot path must not be a symbolic link or reparse point: {path}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
