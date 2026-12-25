namespace DepGraph.Core.Tests;

public sealed class DepGraphPathsTests
{
    [Fact]
    public void FromRepository_PutsStateUnderRepository()
    {
        var repository = Path.Combine(Path.GetTempPath(), "depgraph-test");

        var paths = DepGraphPaths.FromRepository(repository);

        Assert.Equal(Path.Combine(repository, ".depgraph"), paths.StateDirectory);
        Assert.Equal(Path.Combine(repository, ".depgraph", "knowledge"), paths.KnowledgeDirectory);
        Assert.Equal(Path.Combine(repository, ".depgraph", "reports"), paths.ReportsDirectory);
    }

    [Fact]
    public void ResolveSolutionPath_UsesConfiguredRelativeSolution()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-config-test");
        try
        {
            Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            File.WriteAllText(
                Path.Combine(repository.FullName, ".depgraph", "config.json"),
                """{"solution":"src/MyApp.sln"}""");
            Directory.CreateDirectory(Path.Combine(repository.FullName, "src"));
            var solutionPath = Path.Combine(repository.FullName, "src", "MyApp.sln");
            File.WriteAllText(solutionPath, "");

            var paths = DepGraphPaths.FromRepository(repository.FullName);
            var resolved = RepositoryAnalyzer.ResolveSolutionPath(paths, null);

            Assert.Equal(solutionPath, resolved);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
