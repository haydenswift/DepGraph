using System.CommandLine;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class InitCommand : Command
{
    private readonly Option<string?> _solutionOption =
        new("--solution", "-s")
        {
            Description = "Path to a solution file."
        };

    public InitCommand()
        : base("init", "Initialize DepGraph for a repository.")
    {
        Options.Add(_solutionOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult parseResult)
    {
        var rootDirectory = Directory.GetCurrentDirectory();
        var solution = parseResult.GetValue(_solutionOption);

        await new RepositoryInitializer().InitializeAsync(rootDirectory, solution);
        Console.WriteLine(
            $"Initialized DepGraph in {Path.Combine(rootDirectory, ".depgraph")}");

        return 0;
    }
}
