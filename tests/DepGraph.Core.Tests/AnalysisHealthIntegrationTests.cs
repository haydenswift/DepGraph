namespace DepGraph.Core.Tests;

public sealed class AnalysisHealthIntegrationTests
{
    [Theory(Skip = "Repository analysis is being rebuilt.")]
    [InlineData(".sln")]
    [InlineData(".slnx")]
    public async Task AnalyzeAsync_RecordsProjectAndRestoreWarning(string extension)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-health");
        try
        {
            File.WriteAllText(Path.Combine(repository.FullName, "NuGet.Config"),
                """<configuration><packageSources><clear /></packageSources></configuration>""");
            File.WriteAllText(Path.Combine(repository.FullName, "Example.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <Target Name="HealthWarning" BeforeTargets="CollectPackageReferences">
                    <Warning Text="Health test warning" />
                  </Target>
                </Project>
                """);
            var solutionName = $"Example{extension}";
            var classicSolution =
                """
                Microsoft Visual Studio Solution File, Format Version 12.00
                # Visual Studio Version 17
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Example", "Example.csproj", "{CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}"
                EndProject
                Global
                  GlobalSection(SolutionConfigurationPlatforms) = preSolution
                    Debug|Any CPU = Debug|Any CPU
                  EndGlobalSection
                  GlobalSection(ProjectConfigurationPlatforms) = postSolution
                    {CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                    {CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.Build.0 = Debug|Any CPU
                  EndGlobalSection
                EndGlobal
                """;
            File.WriteAllText(Path.Combine(repository.FullName, solutionName),
                extension == ".sln"
                    ? classicSolution
                    : """<Solution><Project Path="Example.csproj" /></Solution>""");

            var progress = new List<string>();
            var result = await new RepositoryAnalyzer().AnalyzeAsync(repository.FullName, solutionName, false, progress.Add);
            var reportPath = Path.Combine(repository.FullName, ".depgraph", "reports", "analysis.json");
            var report = AnalysisDocument.Parse(await File.ReadAllBytesAsync(reportPath));

            Assert.Contains(result.RestoreWarnings!, warning => warning.Contains("Health test warning"));
            Assert.Contains(report.AnalysisHealth!.RestoreWarnings, warning => warning.Contains("Health test warning"));
            var project = Assert.Single(report.AnalysisHealth.ProjectOutcomes);
            Assert.Equal("Example", project.Name);
            Assert.Equal("Example.csproj", project.Path);
            Assert.Equal("analyzed", project.Status);
            Assert.True(project.PackageAssetsPresent);
            Assert.Contains("Collecting NuGet dependency paths for 0 package(s)...", progress);
            Assert.DoesNotContain(progress, message => message.StartsWith("NuGet why ", StringComparison.Ordinal));

            var previousReport = await File.ReadAllTextAsync(reportPath);
            var projectPath = Path.Combine(repository.FullName, "Example.csproj");
            var projectXml = await File.ReadAllTextAsync(projectPath);
            await File.WriteAllTextAsync(projectPath, projectXml.Replace(
                """<Warning Text="Health test warning" />""",
                """<Error Text="Deliberate restore failure" />"""));
            var failedProgress = new List<string>();
            var failure = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
                new RepositoryAnalyzer().AnalyzeAsync(repository.FullName, solutionName, false, failedProgress.Add));
            Assert.Contains("Deliberate restore failure", failure.Message);
            Assert.Contains(failedProgress, message => message.StartsWith("Restoring solution:", StringComparison.Ordinal));
            Assert.DoesNotContain("Writing package knowledge and analysis report...", failedProgress);
            Assert.Equal(previousReport, await File.ReadAllTextAsync(reportPath));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
