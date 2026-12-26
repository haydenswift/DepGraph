using System.CommandLine;

namespace DepGraph.Cli.Commands;

internal sealed class DepGraphRootCommand : RootCommand
{
    public DepGraphRootCommand()
        : base("Repository-specific dependency intelligence for .NET and NuGet.")
    {
        Subcommands.Add(new InitCommand());
        Subcommands.Add(new AnalyzeCommand());
        Subcommands.Add(new ReportCommand());
        Subcommands.Add(new PreviewCommand());
        Subcommands.Add(new ServeCommand());
    }
}
