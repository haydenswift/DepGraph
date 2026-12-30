using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DepGraph.Core;

internal static class DotnetCommand
{
    internal static async Task<IReadOnlyList<string>> RestoreAsync(string solutionPath)
    {
        var (exitCode, output, error) = await RunAsync(
            Path.GetDirectoryName(solutionPath)!, "restore", solutionPath);
        if (exitCode != 0)
            throw new InvalidOperationException($"dotnet restore failed:{Environment.NewLine}{output}{error}");

        return (output + Environment.NewLine + error)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => Regex.IsMatch(line, @"(?:^|:\s*)warning(?:\s+[^:\s]+)?\s*:",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        // Reused MSBuild worker nodes inherit the redirected pipes and idle for ~15 minutes,
        // which would stall ReadToEndAsync long after the command itself has finished.
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start dotnet {string.Join(" ", arguments)}.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await outputTask, await errorTask);
    }
}
