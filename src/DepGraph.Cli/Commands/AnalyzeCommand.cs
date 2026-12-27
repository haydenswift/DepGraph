using System.CommandLine;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class AnalyzeCommand : Command
{
    private readonly Option<string?> _solutionOption =
        new("--solution", "-s")
        {
            Description = "Path to a solution file."
        };

    public AnalyzeCommand()
        : base("analyze", "Analyze dependencies and refresh repository knowledge.")
    {
        Options.Add(_solutionOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult parseResult)
    {
        var rootDirectory = Directory.GetCurrentDirectory();
        var solution = parseResult.GetValue(_solutionOption);
        var result = await new RepositoryAnalyzer()
            .AnalyzeAsync(
                rootDirectory, solution, incremental: false,
                progress: message => Console.Error.WriteLine(message));

        Console.WriteLine(
            $"Analyzed {result.ProjectCount} project(s) and found {result.PackageCount} package(s).");
        Console.WriteLine(
            $"Knowledge written to {Path.Combine(rootDirectory, ".depgraph", "knowledge")}");

        foreach (var warning in (result.RestoreWarnings ?? []).Concat(result.WorkspaceWarnings))
            Console.Error.WriteLine($"Warning: {warning}");

        foreach (var package in result.Packages.Take(20))
        {
            Console.WriteLine(
                $"  {package.PackageId} {package.ResolvedVersion}: {package.UsageHits.Count} usage site(s)");
        }

        if (result.Packages.Count > 20)
            Console.WriteLine($"  ... and {result.Packages.Count - 20} more");

        return 0;
    }
}
