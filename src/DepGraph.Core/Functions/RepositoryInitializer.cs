using System.Text.Json;

namespace DepGraph.Core;

public sealed class RepositoryInitializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public async Task InitializeAsync(string rootDirectory, string? solutionPath)
    {
        var paths = DepGraphPaths.FromRepository(rootDirectory);
        DepGraphPaths.EnsureDirectories(paths);

        var configPath = Path.Combine(paths.StateDirectory, "config.json");
        var config = new
        {
            solution = solutionPath is null
                ? null
                : Path.GetRelativePath(paths.RootDirectory, Path.GetFullPath(solutionPath)),
            language = "dotnet",
            packageManager = "nuget",
            schemaVersion = 1
        };

        await File.WriteAllTextAsync(
            configPath,
            JsonSerializer.Serialize(config, JsonOptions));
    }
}
