using System.CommandLine;
using System.ComponentModel;
using System.Text.Json;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class InitCommand : Command
{
    private readonly Option<string?> _solutionOption =
        new("--solution", "-s")
        {
            Description = "Path to a solution file."
        };
    private readonly Option<bool> _withMcpOption =
        new("--with-mcp")
        {
            Description = "Install the local MCP server and configure the repository's .mcp.json."
        };

    public InitCommand()
        : base("init", "Initialize DepGraph for a repository.")
    {
        Options.Add(_solutionOption);
        Options.Add(_withMcpOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult parseResult)
    {
        var rootDirectory = Directory.GetCurrentDirectory();
        var solution = parseResult.GetValue(_solutionOption);

        if (parseResult.GetValue(_withMcpOption))
        {
            try
            {
                await new McpInitializer().InitializeAsync(rootDirectory, Console.WriteLine);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception or
                                               InvalidOperationException or JsonException)
            {
                Console.Error.WriteLine($"Error: MCP setup failed: {exception.Message}");
                return 1;
            }
        }

        await new RepositoryInitializer().InitializeAsync(rootDirectory, solution);
        Console.WriteLine(
            $"Initialized DepGraph in {Path.Combine(rootDirectory, ".depgraph")}");

        return 0;
    }
}
