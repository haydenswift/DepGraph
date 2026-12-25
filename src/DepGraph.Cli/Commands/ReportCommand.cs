using System.CommandLine;

namespace DepGraph.Cli.Commands;

internal sealed class ReportCommand : Command
{
    private readonly Option<string?> _packageOption =
        new("--package")
        {
            Description = "Package ID to report."
        };

    private readonly Option<string> _formatOption =
        new("--format")
        {
            Description = "Output format: text or json.",
            DefaultValueFactory = _ => "text"
        };

    public ReportCommand()
        : base("report", "Display dependency knowledge.")
    {
        Options.Add(_packageOption);
        Options.Add(_formatOption);
        SetAction(Handle);
    }

    private static int Handle(ParseResult parseResult)
    {
        Console.WriteLine("Reporting engine not implemented yet.");
        return 0;
    }
}
