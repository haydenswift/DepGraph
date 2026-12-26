using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using DepGraph.Core;

namespace DepGraph.Cli.Commands;

internal sealed class PreviewCommand : Command
{
    private readonly Option<string?> _repositoryOption =
        new("--repository") { Description = "Repository containing an existing analysis." };

    private readonly Option<string?> _webDirectoryOption =
        new("--web-dir") { Description = "Path to the DepGraph.Web source directory." };

    private readonly Option<int> _portOption =
        new("--port") { Description = "Local preview port (0 selects an available port).", DefaultValueFactory = _ => 5173 };

    public PreviewCommand()
        : base("preview", "Run a local development preview using an existing analysis.")
    {
        Options.Add(_repositoryOption);
        Options.Add(_webDirectoryOption);
        Options.Add(_portOption);
        SetAction(HandleAsync);
    }

    private async Task<int> HandleAsync(ParseResult parseResult)
    {
        var repository = parseResult.GetValue(_repositoryOption);
        if (string.IsNullOrWhiteSpace(repository))
        {
            Console.Error.WriteLine("Error: Specify the analyzed repository with --repository.");
            return 1;
        }

        var port = parseResult.GetValue(_portOption);
        if (port is < 0 or > 65535)
        {
            Console.Error.WriteLine("Error: Preview port must be between 0 and 65535.");
            return 1;
        }

        try
        {
            var webDirectory = Path.GetFullPath(parseResult.GetValue(_webDirectoryOption)
                ?? FindWebDirectory()
                ?? Path.Combine(Directory.GetCurrentDirectory(), "src", "DepGraph.Web"));
            var scriptPath = Path.Combine(webDirectory, "dev.mjs");
            if (!File.Exists(scriptPath))
                throw new FileNotFoundException("Preview script not found. Specify the DepGraph.Web source directory with --web-dir.", scriptPath);

            var graph = new RepositoryReporter().GenerateGraphData(Path.GetFullPath(repository));
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "node",
                ArgumentList = { scriptPath, port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                WorkingDirectory = webDirectory,
                RedirectStandardInput = true,
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("Could not start the preview server.");

            await process.StandardInput.WriteLineAsync(graph);
            await process.StandardInput.FlushAsync();
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or JsonException or Win32Exception or InvalidOperationException)
        {
            Console.Error.WriteLine($"Error: {exception.Message}");
            return 1;
        }
    }

    private static string? FindWebDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var webDirectory = Path.Combine(directory.FullName, "src", "DepGraph.Web");
            if (File.Exists(Path.Combine(webDirectory, "dev.mjs")))
                return webDirectory;
        }

        return null;
    }
}
