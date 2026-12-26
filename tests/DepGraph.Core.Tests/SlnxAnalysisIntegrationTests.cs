using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DepGraph.Core.Tests;

public sealed class SlnxAnalysisIntegrationTests
{
    [Theory]
    [InlineData(".sln")]
    [InlineData(".slnx")]
    public async Task AnalyzeAsync_IncludesProjectReferencesPackagesAndNugetWhy(string extension)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph solution ");
        try
        {
            var root = repository.FullName;
            Directory.CreateDirectory(Path.Combine(root, "feed"));
            Directory.CreateDirectory(Path.Combine(root, "src", "App"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Library"));
            for (var index = 0; index < 25; index++)
                File.WriteAllText(Path.Combine(root, "src", "App", $"File{index}.cs"), "");
            using (var package = ZipFile.Open(Path.Combine(root, "feed", "depgraph.test.sample.1.0.0.nupkg"), ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(package.CreateEntry("depgraph.test.sample.nuspec").Open());
                writer.Write("""
                    <?xml version="1.0"?>
                    <package><metadata><id>depgraph.test.sample</id><version>1.0.0</version>
                    <authors>DepGraph</authors><description>Local test package</description>
                    <dependencies><group targetFramework="net10.0">
                      <dependency id="depgraph.test.child" version="[1.0.0]" />
                    </group></dependencies></metadata></package>
                    """);
            }
            using (var package = ZipFile.Open(Path.Combine(root, "feed", "depgraph.test.child.1.0.0.nupkg"), ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(package.CreateEntry("depgraph.test.child.nuspec").Open());
                writer.Write("""
                    <?xml version="1.0"?>
                    <package><metadata><id>depgraph.test.child</id><version>1.0.0</version>
                    <authors>DepGraph</authors><description>Local test dependency</description></metadata></package>
                    """);
            }
            File.WriteAllText(Path.Combine(root, "NuGet.Config"),
                """
                <configuration>
                  <packageSources><clear /><add key="local" value="./feed" /></packageSources>
                  <config><add key="globalPackagesFolder" value="./cache" /></config>
                </configuration>
                """);
            File.WriteAllText(Path.Combine(root, "src", "App", "App.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Library/Library.csproj" />
                    <PackageReference Include="depgraph.test.sample" Version="1.0.0" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(root, "src", "Library", "Library.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            var solutionName = $"Example{extension}";
            var slnx = """
                <Solution>
                  <Folder Name="/src/">
                    <Project Path="src/App/App.csproj" />
                    <Project Path="src/Library/Library.csproj" />
                  </Folder>
                </Solution>
                """;
            var sln = """
                Microsoft Visual Studio Solution File, Format Version 12.00
                # Visual Studio Version 17
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "src/App/App.csproj", "{CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Library", "src/Library/Library.csproj", "{9208C292-25E9-4A9B-ADEE-B003C0EF5DF8}"
                EndProject
                Global
                  GlobalSection(SolutionConfigurationPlatforms) = preSolution
                    Debug|Any CPU = Debug|Any CPU
                  EndGlobalSection
                  GlobalSection(ProjectConfigurationPlatforms) = postSolution
                    {CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                    {CBB8C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.Build.0 = Debug|Any CPU
                    {9208C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                    {9208C292-25E9-4A9B-ADEE-B003C0EF5DF8}.Debug|Any CPU.Build.0 = Debug|Any CPU
                  EndGlobalSection
                EndGlobal
                """;
            File.WriteAllText(Path.Combine(root, solutionName), extension == ".sln" ? sln : slnx);
            var existingKnowledge = Path.Combine(root, ".depgraph", "knowledge", "depgraph.test.sample");
            Directory.CreateDirectory(existingKnowledge);
            File.WriteAllText(Path.Combine(existingKnowledge, "SKILL.md"), "Outdated knowledge");

            var progress = new List<string>();
            var reportPath = Path.Combine(root, ".depgraph", "reports", "analysis.json");
            var reportExistedDuringNugetWhy = false;
            var result = await new RepositoryAnalyzer().AnalyzeAsync(root, null, false, message =>
            {
                progress.Add(message);
                if (message.StartsWith("NuGet why ", StringComparison.Ordinal))
                    reportExistedDuringNugetWhy |= File.Exists(reportPath);
            });
            var analysis = AnalysisDocument.Parse(await File.ReadAllBytesAsync(
                reportPath));

            Assert.Equal(2, result.ProjectCount);
            Assert.StartsWith("Locating solution", progress[0]);
            Assert.Contains(progress, message => message.StartsWith("Restoring solution:", StringComparison.Ordinal));
            Assert.Contains(progress, message => message.StartsWith("Analyzing project 1/2:", StringComparison.Ordinal));
            Assert.Contains(progress, message => message.StartsWith("Analyzing project 2/2:", StringComparison.Ordinal));
            Assert.Contains(progress, message => message.StartsWith("Tracing project references 2/2:", StringComparison.Ordinal));
            Assert.Contains("  Analyzed 25 source file(s) in App.", progress);
            Assert.Contains("  Traced 25 source file(s) in App.", progress);
            Assert.Contains(progress, message => message.StartsWith("NuGet why 1/2:", StringComparison.Ordinal));
            Assert.Contains(progress, message => message.StartsWith("NuGet why 2/2:", StringComparison.Ordinal));
            Assert.Equal("Writing package knowledge and analysis report...", progress[^1]);
            Assert.False(reportExistedDuringNugetWhy);
            Assert.Equal(solutionName, analysis.Solution);
            Assert.Contains(analysis.ProjectReferences!, reference =>
                reference.SourceProject == "App" && reference.TargetProject == "Library");
            Assert.Equal(2, analysis.Packages.Count);
            var profile = Assert.Single(analysis.Packages, package => package.PackageId == "depgraph.test.sample");
            Assert.Equal("1.0.0", profile.ResolvedVersion);
            Assert.Contains("App", profile.DirectProjects);
            var child = Assert.Single(analysis.Packages, package => package.PackageId == "depgraph.test.child");
            Assert.Contains("App", child.TransitiveProjects);
            var dependencyGraph = Assert.Single(analysis.DependencyGraphs!, graph =>
                graph.Project == "App" && graph.Target == "net10.0");
            Assert.Contains(dependencyGraph.Roots, root => root.StartsWith("depgraph.test.sample/", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(dependencyGraph.Roots, root => root.StartsWith("Library/", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(dependencyGraph.Edges, edge =>
                edge.Source.StartsWith("depgraph.test.sample/", StringComparison.OrdinalIgnoreCase) &&
                edge.Target.StartsWith("depgraph.test.child/", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(dependencyGraph.Warnings);
            Assert.Equal(2, analysis.AnalysisHealth!.ProjectOutcomes.Count);
            Assert.All(analysis.AnalysisHealth.ProjectOutcomes, project => Assert.Equal("analyzed", project.Status));

            foreach (var packageId in new[] { "depgraph.test.sample", "depgraph.test.child" })
            {
                var skill = await File.ReadAllTextAsync(
                    Path.Combine(root, ".depgraph", "knowledge", packageId, "SKILL.md"));
                Assert.Contains("## NuGet why analysis", skill);
                Assert.DoesNotContain("Outdated knowledge", skill);

                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "dotnet",
                    ArgumentList = { "nuget", "why", Path.Combine(root, solutionName), packageId },
                    WorkingDirectory = root,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                })!;
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                var output = await outputTask;
                var error = await errorTask;
                Assert.True(process.ExitCode == 0, error);
                Assert.False(string.IsNullOrWhiteSpace(output));
                foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
                {
                    var plainLine = Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]", "").TrimEnd(' ', '\t');
                    if (!string.IsNullOrWhiteSpace(plainLine))
                        Assert.Contains(plainLine, skill);
                }
                var escapeIndex = skill.IndexOf("\u001b[", StringComparison.Ordinal);
                Assert.True(escapeIndex < 0, escapeIndex < 0 ? "" :
                    string.Join(" ", skill.Skip(escapeIndex).Take(20).Select(character => ((int)character).ToString("X2"))));
                if (packageId == "depgraph.test.child")
                    Assert.Contains("depgraph.test.sample", skill);
            }
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }
}
