using System.CommandLine;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DepGraph.Cli.Upgrade;
using DepGraph.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DepGraph.Cli.Commands;

internal sealed class ServeCommand : Command
{
    private readonly Option<string?> _repositoryOption =
        new("--repository") { Description = "Repository containing an existing analysis." };
    private readonly Option<string?> _modelOption =
        new("--model") { Description = "Model name configured on the local server." };
    private readonly Option<string> _endpointOption =
        new("--model-endpoint")
        {
            Description = "Local OpenAI-compatible chat completions URL.",
            DefaultValueFactory = _ => "http://127.0.0.1:11434/v1/chat/completions"
        };
    private readonly Option<int> _portOption =
        new("--port") { Description = "Dashboard port (0 selects an available port).", DefaultValueFactory = _ => 5180 };

    public ServeCommand() : base("serve", "Run a read-only local dashboard with AI upgrade planning.")
    {
        Options.Add(_repositoryOption);
        Options.Add(_modelOption);
        Options.Add(_endpointOption);
        Options.Add(_portOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult result)
    {
        var repository = result.GetValue(_repositoryOption);
        var model = result.GetValue(_modelOption);
        var port = result.GetValue(_portOption);
        var endpointText = result.GetValue(_endpointOption);
        if (string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(model) || model.Length > 200 ||
            port is < 0 or > 65535)
        {
            Console.Error.WriteLine("Error: Specify --repository, --model and a valid --port.");
            return 1;
        }
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttp || endpoint.Host != "127.0.0.1" ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment))
        {
            Console.Error.WriteLine("Error: --model-endpoint must be an HTTP URL on 127.0.0.1 without credentials, query, or fragment.");
            return 1;
        }

        try
        {
            var paths = DepGraphPaths.FromRepository(Path.GetFullPath(repository));
            var analysisPath = Path.Combine(paths.ReportsDirectory, "analysis.json");
            if (!File.Exists(analysisPath))
                throw new FileNotFoundException("Analysis report not found. Run 'depgraph analyze' first.");
            var analysis = AnalysisDocument.Parse(await File.ReadAllBytesAsync(analysisPath));
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var html = new RepositoryReporter().GenerateHtml(analysis)
                .Replace("</head>", $"<meta name=\"depgraph-token\" content=\"{token}\">\n</head>", StringComparison.Ordinal);
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                Args = [],
                ApplicationName = typeof(ServeCommand).Assembly.FullName,
                EnvironmentName = Environments.Production
            });
            builder.Configuration.Sources.Clear();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, port);
                options.Limits.MaxRequestBodySize = 64 * 1024;
            });
            builder.Services.AddProblemDetails();
            builder.Services.AddOpenApi();
            builder.Services.AddSingleton<IUpgradePlanService>(_ => new UpgradePlanService(
                analysis, model.Trim(), endpoint,
                new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
                {
                    Timeout = TimeSpan.FromMinutes(2)
                }));
            await using var app = builder.Build();
            app.UseExceptionHandler();
            app.UseStatusCodePages();
            app.MapUpgradeEndpoints(html, token);
            app.MapOpenApi();
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single();
            Console.WriteLine($"Local dashboard: {address}/");
            Console.WriteLine($"Model endpoint: {endpoint} (model: {model.Trim()})");
            Console.WriteLine("The analysis is a startup snapshot. Restart to load a newer report.");
            await app.WaitForShutdownAsync();
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Error: {exception.Message}");
            return 1;
        }
    }
}
