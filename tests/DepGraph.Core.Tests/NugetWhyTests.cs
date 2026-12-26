namespace DepGraph.Core.Tests;

public sealed class NugetWhyTests
{
    [Fact]
    public void FormatNugetWhyOutput_RemovesAnsiAndPaddingWithoutChangingTree()
    {
        var output = "Project 'Other' does not have a dependency on 'Humanizer.Core'.   \r\n" +
            "Project 'App' has the following dependency graph(s):  \r\n\r\n" +
            "  [net10.0]       \r\n" +
            "  └── Parent (v1.0.0)   \t\r\n" +
            "      └── \u001b[38;5;14mHumanizer.Core (v2.14.1)\u001b[0m      \r\n\r\n";

        var formatted = RepositoryAnalyzer.FormatNugetWhyOutput(output);

        Assert.Equal(
            "```text\n" +
            "Project 'Other' does not have a dependency on 'Humanizer.Core'.\n" +
            "Project 'App' has the following dependency graph(s):\n\n" +
            "  [net10.0]\n" +
            "  └── Parent (v1.0.0)\n" +
            "      └── Humanizer.Core (v2.14.1)\n" +
            "```",
            formatted);
    }

    [Fact]
    public void FormatNugetWhyOutput_PreservesCodeFenceCharacters()
    {
        var formatted = RepositoryAnalyzer.FormatNugetWhyOutput("Project ``` name\nDependency\n");

        Assert.Equal("````text\nProject ``` name\nDependency\n````", formatted);
    }

    [Fact]
    public async Task RunNugetWhyAsync_ReportsCommandFailure()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-nuget-why");
        try
        {
            var solution = Path.Combine(repository.FullName, "missing.slnx");

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RepositoryAnalyzer.RunNugetWhyAsync(solution, "Example.Package"));

            Assert.Contains("dotnet nuget why failed", error.Message);
            Assert.Contains("Example.Package", error.Message);
            Assert.Contains("exit code", error.Message);
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
