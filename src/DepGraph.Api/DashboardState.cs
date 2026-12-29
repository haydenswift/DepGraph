using DepGraph.Api.Upgrade;
using DepGraph.Core;

namespace DepGraph.Api;

internal sealed class DashboardState
{
    private readonly object _sync = new();
    private readonly string _repository;
    private AnalysisDocument? _analysis;

    public DashboardState(string repository, AnalysisDocument? analysis)
    {
        _repository = Path.GetFullPath(repository);
        Update(analysis);
    }

    public string GenerateHtml(string token)
    {
        AnalysisDocument? analysis;
        lock (_sync)
            analysis = _analysis;
        return new RepositoryReporter().GenerateHtml(analysis ?? new AnalysisDocument { Packages = [] })
            .Replace("</head>", $"<meta name=\"depgraph-token\" content=\"{token}\">\n" +
                $"<meta name=\"depgraph-analyzed\" content=\"{(analysis is null ? "false" : "true")}\">\n" +
                "<meta name=\"depgraph-ai-enabled\" content=\"false\">\n</head>",
                StringComparison.Ordinal);
    }

    public void Update(AnalysisDocument? analysis)
    {
        lock (_sync)
            _analysis = analysis;
    }

    public PackageHandoffBundle CreatePackageHandoffBundle(string packageId)
    {
        AnalysisDocument analysis;
        lock (_sync)
            analysis = _analysis ?? throw new InvalidOperationException("Run analysis before downloading package context.");
        return PackageHandoffBundleWriter.Create(_repository, analysis, packageId);
    }
}
