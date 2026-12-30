using System.Text.Json;

namespace DepGraph.Core;

public class CSharpSolutionLocator : ISolutionLocator
{
    public string ResolveSolutionPath(DepGraphPaths paths, string? solutionPath)
    {
        if (!string.IsNullOrWhiteSpace(solutionPath))
        {
            var explicitPath = Path.GetFullPath(solutionPath, paths.RootDirectory);
            if (!File.Exists(explicitPath))
                throw new FileNotFoundException("Solution file not found.", explicitPath);
            return explicitPath;
        }

        var configPath = Path.Combine(paths.StateDirectory, "config.json");
        if (File.Exists(configPath))
        {
            using var config = JsonDocument.Parse(File.ReadAllBytes(configPath));
            if (config.RootElement.TryGetProperty("solution", out var solutionElement))
            {
                var configured = solutionElement.GetString();
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    var configuredPath = Path.GetFullPath(configured, paths.RootDirectory);
                    if (!File.Exists(configuredPath))
                        throw new FileNotFoundException("Configured solution file not found.", configuredPath);
                    return configuredPath;
                }
            }
        }

        var slnFiles = Directory
            .EnumerateFiles(paths.RootDirectory, "*.sln", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(paths.RootDirectory, "*.slnx", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .ToArray();

        if (slnFiles.Length == 1)
            return slnFiles[0];

        if (slnFiles.Length > 1)
        {
            throw new InvalidOperationException(
                "Multiple .sln or .slnx files were found. Specify one with --solution or run 'depgraph init --solution <path>'.");
        }

        throw new InvalidOperationException(
            "No .sln or .slnx file was found. Specify one with --solution or run 'depgraph init --solution <path>'.");
    }
}
