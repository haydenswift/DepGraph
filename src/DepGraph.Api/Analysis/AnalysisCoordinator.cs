using DepGraph.Core;
using Microsoft.Extensions.Logging;

namespace DepGraph.Api.Analysis;

/// <summary>Current state and recent progress of repository analysis.</summary>
internal sealed record AnalysisStatusResponse(string Status, IReadOnlyList<string> Progress, string? Error);

internal sealed class AnalysisCoordinator(string repository, DashboardState dashboard, ILogger<AnalysisCoordinator> logger)
{
    private readonly object _sync = new();
    private readonly List<string> _progress = [];
    private string _status = "idle";
    private string? _error;

    public AnalysisStatusResponse GetStatus()
    {
        lock (_sync)
            return new(_status, _progress.ToArray(), _error);
    }

    public bool TryStart()
    {
        lock (_sync)
        {
            if (_status == "running")
                return false;
            _status = "running";
            _error = null;
            _progress.Clear();
            _ = Task.Run(RunAsync);
            return true;
        }
    }

    private void ReportProgress(string message)
    {
        lock (_sync)
        {
            if (_progress.Count == 50)
                _progress.RemoveAt(0);
            _progress.Add(message);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await new RepositoryAnalyzer().AnalyzeAsync(repository, null, incremental: false, ReportProgress);
            ReportProgress("Generating the offline HTML report...");
            await new RepositoryReporter().GenerateAsync(repository, null, "html");
            var path = Path.Combine(DepGraphPaths.FromRepository(repository).ReportsDirectory, "analysis.json");
            var analysis = AnalysisDocument.Parse(await File.ReadAllBytesAsync(path));
            dashboard.Update(analysis);
            lock (_sync)
                _status = "completed";
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Repository analysis failed.");
            lock (_sync)
            {
                _error = $"Analysis or report generation failed: {exception.Message} Files may have been partially updated.";
                _status = "failed";
            }
        }
    }
}
