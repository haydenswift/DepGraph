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

    [Theory]
    [InlineData("MyApp.sln")]
    [InlineData("MyApp.slnx")]
    [InlineData("MyApp.SLNX")]
    public void ResolveSolutionPath_DiscoversEitherSolutionFormat(string fileName)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-discovery-test");
        try
        {
            var solutionPath = Path.Combine(repository.FullName, fileName);
            File.WriteAllText(solutionPath, "");
            var ignoredDirectory = Directory.CreateDirectory(Path.Combine(repository.FullName, "obj"));
            File.WriteAllText(Path.Combine(ignoredDirectory.FullName, "ignored.slnx"), "");

            var resolved = RepositoryAnalyzer.ResolveSolutionPath(
                DepGraphPaths.FromRepository(repository.FullName), null);

            Assert.Equal(solutionPath, resolved);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResolveSolutionPath_RequiresSelectionWhenBothFormatsExist()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-multiple-solutions-test");
        try
        {
            File.WriteAllText(Path.Combine(repository.FullName, "App.sln"), "");
            var slnx = Path.Combine(repository.FullName, "App.slnx");
            File.WriteAllText(slnx, "");
            var paths = DepGraphPaths.FromRepository(repository.FullName);

            var error = Assert.Throws<InvalidOperationException>(
                () => RepositoryAnalyzer.ResolveSolutionPath(paths, null));
            Assert.Contains("--solution", error.Message);
            Assert.Equal(slnx, RepositoryAnalyzer.ResolveSolutionPath(paths, "App.slnx"));

            Directory.CreateDirectory(paths.StateDirectory);
            File.WriteAllText(Path.Combine(paths.StateDirectory, "config.json"), """{"solution":"App.slnx"}""");
            Assert.Equal(slnx, RepositoryAnalyzer.ResolveSolutionPath(paths, null));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
