namespace DepGraph.Core;

public interface ISourceAnalyzer
{
    Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress);
}
