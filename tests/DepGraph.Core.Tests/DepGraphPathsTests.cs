namespace DepGraph.Core.Tests;

public sealed class DepGraphPathsTests
{
    private static readonly ISolutionLocator Locator = new CSharpSolutionLocator();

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
            var resolved = Locator.ResolveSolutionPath(paths, null);

            Assert.Equal(solutionPath, resolved);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResolveSolutionPath_DiscoversSlnxAndIgnoresBuildDirectories()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-slnx-discovery");
        try
        {
            var solution = Path.Combine(repository.FullName, "Example.slnx");
            File.WriteAllText(solution, "");
            var outputDirectory = Directory.CreateDirectory(Path.Combine(repository.FullName, "bin"));
            File.WriteAllText(Path.Combine(outputDirectory.FullName, "Other.sln"), "");

            var result = Locator.ResolveSolutionPath(DepGraphPaths.FromRepository(repository.FullName), null);

            Assert.Equal(solution, result);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResolveSolutionPath_RequiresSelectionWhenBothFormatsExist()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-mixed-solutions");
        try
        {
            File.WriteAllText(Path.Combine(repository.FullName, "Example.sln"), "");
            var slnx = Path.Combine(repository.FullName, "Example.slnx");
            File.WriteAllText(slnx, "");
            var paths = DepGraphPaths.FromRepository(repository.FullName);

            var error = Assert.Throws<InvalidOperationException>(() => Locator.ResolveSolutionPath(paths, null));
            Assert.Contains(".slnx", error.Message);
            Assert.Equal(slnx, Locator.ResolveSolutionPath(paths, "Example.slnx"));

            Directory.CreateDirectory(paths.StateDirectory);
            File.WriteAllText(Path.Combine(paths.StateDirectory, "config.json"), """{"solution":"Example.slnx"}""");
            Assert.Equal(slnx, Locator.ResolveSolutionPath(paths, null));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
