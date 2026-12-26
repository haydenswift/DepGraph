using System.CommandLine;
using System.Text.Json;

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
            Description = "Output format: text, json, or html.",
            DefaultValueFactory = _ => "text"
        };

    public ReportCommand()
        : base("report", "Display dependency knowledge.")
    {
        Options.Add(_packageOption);
        Options.Add(_formatOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult parseResult)
    {
        var rootDirectory = Directory.GetCurrentDirectory();
        var package = parseResult.GetValue(_packageOption);
        var format = parseResult.GetValue(_formatOption) ?? "text";

        try
        {
            var report = new DepGraph.Core.RepositoryReporter()
                .GenerateAsync(rootDirectory, package, format);
            Console.WriteLine(await report);
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or FileNotFoundException
            or JsonException)
        {
            Console.Error.WriteLine($"Error: {exception.Message}");
            return 1;
        }
    }
}
