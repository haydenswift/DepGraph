namespace DepGraph.Core;

public sealed class TypeScriptAnalyzer : ISourceAnalyzer
{
    public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress) =>
        throw new NotImplementedException("TypeScript source analysis is not implemented.");
}
