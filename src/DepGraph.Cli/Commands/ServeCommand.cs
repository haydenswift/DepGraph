using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Data.Common;
using System.Text.Json;
using DepGraph.Api;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class ServeCommand : Command
{
    private readonly Option<string?> _repositoryOption =
        new("--repository") { Description = "Initialized repository (defaults to the current directory)." };
    private readonly Option<string?> _modelOption =
        new("--model") { Description = "Model name configured on the local server." };
    private readonly Option<string> _providerOption =
        new("--ai-provider") { Description = "AI provider (currently: ollama).", DefaultValueFactory = _ => "ollama" };
    private readonly Option<string> _endpointOption =
        new("--model-endpoint")
        {
            Description = "Local OpenAI-compatible chat completions URL.",
            DefaultValueFactory = _ => "http://127.0.0.1:11434/v1/chat/completions"
        };
    private readonly Option<int> _portOption =
        new("--port") { Description = "Dashboard port (0 selects an available port).", DefaultValueFactory = _ => 5180 };
    private readonly Option<bool> _noOpenOption =
        new("--no-open") { Description = "Print the dashboard address without opening a browser." };

    public ServeCommand() : base("serve", "Run the local dashboard.")
    {
        Options.Add(_repositoryOption);
        Options.Add(_modelOption);
        Options.Add(_providerOption);
        Options.Add(_endpointOption);
        Options.Add(_portOption);
        Options.Add(_noOpenOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult result)
    {
        var repository = result.GetValue(_repositoryOption) ?? Directory.GetCurrentDirectory();
        var model = result.GetValue(_modelOption);
        var provider = result.GetValue(_providerOption);
        var port = result.GetValue(_portOption);
        var endpointText = result.GetValue(_endpointOption);
        if (string.IsNullOrWhiteSpace(repository) || (model is not null && (string.IsNullOrWhiteSpace(model) || model.Length > 200)) ||
            port is < 0 or > 65535)
        {
            Console.Error.WriteLine("Error: Specify a valid repository, model, and port.");
            return 1;
        }
        if (!string.Equals(provider, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Error: Unsupported --ai-provider. The available provider is 'ollama'.");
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
            if (!Directory.Exists(paths.StateDirectory))
                throw new DirectoryNotFoundException("DepGraph is not initialized. Run 'depgraph init' first.");
            var analysis = File.Exists(analysisPath)
                ? AnalysisDocument.Parse(await File.ReadAllBytesAsync(analysisPath))
                : null;
            await using var server = await DashboardServer.StartAsync(paths.RootDirectory, analysis, model?.Trim(), endpoint, port,
                endpointOverride: result.GetResult(_endpointOption) is { Implicit: false });
            Console.WriteLine($"Local dashboard: {server.Address}/");
            if (model is not null)
                Console.WriteLine($"AI provider: ollama; model endpoint: {endpoint} (model: {model.Trim()})");
            else
                Console.WriteLine("Configure AI planning in the dashboard Integrations page.");
            if (!result.GetValue(_noOpenOption))
            {
                try
                {
                    if (Process.Start(new ProcessStartInfo(server.Address) { UseShellExecute = true }) is null)
                        Console.Error.WriteLine("Warning: Could not open a browser. Open the dashboard address above.");
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
                {
                    Console.Error.WriteLine($"Warning: Could not open a browser: {exception.Message}. Open the dashboard address above.");
                }
            }
            await server.WaitForShutdownAsync();
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or JsonException or InvalidOperationException or DbException)
        {
            Console.Error.WriteLine($"Error: {exception.Message}");
            return 1;
        }
    }
}
