using DepGraph.AI;
using DepGraph.AI.Upgrade;
using DepGraph.Core;

namespace DepGraph.Api;

internal sealed class DashboardState
{
    private readonly object _sync = new();
    private IAiProvider? _provider;
    private AnalysisDocument? _analysis;
    private IUpgradePlanService? _upgradeService;

    public DashboardState(AnalysisDocument? analysis, IAiProvider? provider)
    {
        _provider = provider;
        Update(analysis);
    }

    public bool AiEnabled
    {
        get { lock (_sync) return _provider is not null; }
    }

    public void SetProvider(IAiProvider? provider)
    {
        lock (_sync)
        {
            _provider = provider;
            _upgradeService = _analysis is not null && provider is not null
                ? new UpgradePlanService(_analysis, provider)
                : null;
        }
    }

    public string GenerateHtml(string token)
    {
        AnalysisDocument? analysis;
        lock (_sync)
            analysis = _analysis;
        return new RepositoryReporter().GenerateHtml(analysis ?? new AnalysisDocument { Packages = [] })
            .Replace("</head>", $"<meta name=\"depgraph-token\" content=\"{token}\">\n" +
                $"<meta name=\"depgraph-analyzed\" content=\"{(analysis is null ? "false" : "true")}\">\n" +
                $"<meta name=\"depgraph-ai-enabled\" content=\"{(AiEnabled ? "true" : "false")}\">\n</head>",
                StringComparison.Ordinal);
    }

    public void Update(AnalysisDocument? analysis)
    {
        lock (_sync)
        {
            _analysis = analysis;
            _upgradeService = analysis is not null && _provider is not null
                ? new UpgradePlanService(analysis, _provider)
                : null;
        }
    }

    public IUpgradePlanService GetUpgradeService()
    {
        lock (_sync)
            return _upgradeService ?? throw new InvalidOperationException(
                _provider is null
                    ? "AI planning is not configured. Configure Ollama in Integrations."
                    : "Run analysis before generating an AI upgrade plan.");
    }
}
