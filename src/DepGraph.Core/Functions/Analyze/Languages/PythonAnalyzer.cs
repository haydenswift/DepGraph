namespace DepGraph.Core;

public sealed class PythonAnalyzer : ISourceAnalyzer
{
    public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress) =>
        throw new NotImplementedException("Python source analysis is not implemented.");
}
