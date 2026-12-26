namespace DepGraph.Core;

public sealed record DepGraphPaths(
    string RootDirectory,
    string StateDirectory,
    string KnowledgeDirectory,
    string ReportsDirectory)
{
    public static DepGraphPaths FromRepository(string rootDirectory)
    {
        var fullRoot = Path.GetFullPath(rootDirectory);
        var stateDirectory = Path.Combine(fullRoot, ".depgraph");

        return new DepGraphPaths(
            fullRoot,
            stateDirectory,
            Path.Combine(stateDirectory, "knowledge"),
            Path.Combine(stateDirectory, "reports"));
    }

    public static void EnsureDirectories(DepGraphPaths paths)
    {
        Directory.CreateDirectory(paths.StateDirectory);
        Directory.CreateDirectory(paths.KnowledgeDirectory);
        Directory.CreateDirectory(paths.ReportsDirectory);
    }
}
