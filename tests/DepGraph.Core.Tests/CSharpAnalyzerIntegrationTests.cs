using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Json.Schema;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DepGraph.Core.Tests;

public sealed class CSharpAnalyzerIntegrationTests
{
    [Fact]
    public async Task AnalyzeAsync_ReportsExternalProjectInSnapshotAsUnanalyzed()
    {
        var temporary = Directory.CreateTempSubdirectory("depgraph-external-");
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(temporary.FullName, "repository")).FullName;
            var external = Directory.CreateDirectory(Path.Combine(temporary.FullName, "external")).FullName;
            await File.WriteAllTextAsync(Path.Combine(root, "Example.slnx"),
                """<Solution><Project Path="App.csproj" /></Solution>""");
            await File.WriteAllTextAsync(Path.Combine(root, "App.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup><ProjectReference Include="../external/External.csproj" /></ItemGroup></Project>""");
            await File.WriteAllTextAsync(Path.Combine(external, "External.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");

            var evidence = await new CSharpAnalyzer().AnalyzeAsync(root, null, null);
            var snapshot = Assert.IsType<ResolutionSnapshot>(evidence.ResolutionSnapshot);
            Assert.Equal("partial", snapshot.Coverage);
            var graph = Assert.Single(snapshot.Graphs);
            var reference = Assert.Single(snapshot.ProjectReferences);
            Assert.Equal("outside-repository", reference.Analysis);
            Assert.Null(reference.TargetProject);
            Assert.Equal("partial", graph.Status);
            Assert.Contains(snapshot.Diagnostics, item => item.Message.Contains("could not be analyzed", StringComparison.Ordinal) ||
                                                          item.Message.Contains("outside the repository", StringComparison.Ordinal));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(".sln")]
    [InlineData(".slnx")]
    public async Task AnalyzeAsync_CollectsResolvedUsageAndWritesLegacyReport(string extension)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-csharp ");
        try
        {
            var root = repository.FullName;
            CreateRepository(root, extension);
            await DotnetCommand.RestoreAsync(Path.Combine(root, "src", "Library", "Library.csproj"));
            var progress = new List<string>();
            var evidence = await new CSharpAnalyzer().AnalyzeAsync(root, null, progress.Add);

            using var json = JsonDocument.Parse(evidence.ToJson());
            Assert.True(AnalysisEvidenceSchemaTests.Schema.Evaluate(
                json.RootElement, new EvaluationOptions { RequireFormatValidation = true }).IsValid);
            Assert.Equal(2, evidence.Projects.Items.Count);
            var projectIds = evidence.Projects.Items.Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
            var producerIds = evidence.Analysis.Producers.Select(producer => producer.Id).ToHashSet(StringComparer.Ordinal);
            Assert.All(evidence.Packages.Items.SelectMany(package => package.Resolutions.Items),
                resolution =>
                {
                    Assert.Contains(resolution.ProjectId, projectIds);
                    Assert.Contains(resolution.ProducerId, producerIds);
                });
            Assert.All(evidence.Packages.Items.SelectMany(package => package.Usage.Items),
                usage =>
                {
                    Assert.Contains(usage.ProjectId, projectIds);
                    Assert.Contains(usage.ProducerId, producerIds);
                });
            Assert.Contains(evidence.ProjectReferences.Items, reference =>
                reference.SourceProjectId == "src/App/App.csproj" && reference.TargetProjectId == "src/Library/Library.csproj");

            var parent = Assert.Single(evidence.Packages.Items, package => package.Name == "depgraph.parent");
            Assert.Contains(parent.Resolutions.Items, resolution =>
                resolution.ProjectId == "src/Library/Library.csproj" && resolution.Version == "1.0.0" &&
                resolution.Target == "net10.0" && resolution.Relationship == "direct");
            Assert.Contains(parent.Resolutions.Items, resolution =>
                resolution.ProjectId == "src/App/App.csproj" && resolution.Relationship == "transitive");
            var child = Assert.Single(evidence.Packages.Items, package => package.Name == "depgraph.child");
            Assert.Contains(child.Resolutions.Items, resolution =>
                resolution.ProjectId == "src/App/App.csproj" && resolution.Version == "1.0.0" &&
                resolution.Relationship == "transitive");
            Assert.Contains(child.Usage.Items, usage =>
                usage.File == "src/App/Program.cs" && usage.Line == 1 &&
                usage.Symbol!.Contains("Widget", StringComparison.Ordinal) &&
                usage.Kind == "resolved-symbol" && usage.Target is null);
            Assert.DoesNotContain("private-value", evidence.ToJson());
            Assert.Equal("complete", evidence.DependencyGraphs.Status);
            var appGraph = Assert.Single(evidence.DependencyGraphs.Items, graph =>
                graph.ProjectId == "src/App/App.csproj" && graph.Target == "net10.0");
            var libraryNode = Assert.Single(appGraph.Nodes.OfType<EvidenceProjectNode>(), node => node.ProjectId == "src/Library/Library.csproj");
            Assert.Contains(libraryNode.Id, appGraph.Roots);
            Assert.Contains(appGraph.Nodes.OfType<EvidencePackageNode>(), node => node.PackageId == child.Id);
            Assert.Contains(progress, message => message.StartsWith("Restoring solution:", StringComparison.Ordinal));

            var reportDirectory = Directory.CreateDirectory(Path.Combine(root, ".depgraph", "reports"));
            var reportPath = Path.Combine(reportDirectory.FullName, "analysis.json");
            const string previousReport = "previous report";
            await File.WriteAllTextAsync(reportPath, previousReport);
            var packageDirectory = Directory.CreateDirectory(
                Path.Combine(root, ".depgraph", "knowledge", "depgraph.child"));
            var existingSkill = Path.Combine(packageDirectory.FullName, "SKILL.md");
            await File.WriteAllTextAsync(existingSkill, "user content");

            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "DepGraph.Cli.dll"));
            startInfo.ArgumentList.Add("analyze");
            startInfo.ArgumentList.Add("--solution");
            startInfo.ArgumentList.Add($"Example{extension}");
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start the DepGraph CLI.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail($"The DepGraph CLI did not exit in time.{Environment.NewLine}{await stdout}{await stderr}");
            }
            var errorOutput = await stderr;
            Assert.True(process.ExitCode == 0, errorOutput);
            Assert.Contains("package skills written", await stdout, StringComparison.OrdinalIgnoreCase);
            var skill = await File.ReadAllTextAsync(Path.Combine(root, ".depgraph", "knowledge", "nuget", "depgraph.child", "SKILL.md"));
            Assert.Contains("1.0.0", skill);
            Assert.Contains("Widget", skill);
            Assert.Contains("One controlling direct reference: package `depgraph.parent`", skill);
            Assert.Contains("One controlling direct reference: project `Library` (`src/Library/Library.csproj`)", skill);
            Assert.Contains("Shortest recorded path: project `App` (`src/App/App.csproj`) -> project `Library` (`src/Library/Library.csproj`)", skill);
            Assert.Contains("package `depgraph.parent` (`nuget:depgraph.parent`), version: `1.0.0` -> package `depgraph.child`", skill);
            Assert.DoesNotContain("private-value", skill);
            Assert.Contains("lookup_osv_advisories", skill);
            Assert.Equal("user content", await File.ReadAllTextAsync(existingSkill));
            var generatedReport = await File.ReadAllTextAsync(reportPath);
            Assert.NotEqual(previousReport, generatedReport);
            var snapshotPath = Path.Combine(reportDirectory.FullName, "resolution-snapshot.json");
            var successfulSnapshot = await File.ReadAllTextAsync(snapshotPath);
            using var snapshot = JsonDocument.Parse(successfulSnapshot);
            Assert.Equal(1, snapshot.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("success", snapshot.RootElement.GetProperty("restoreStatus").GetString());
            var graphs = snapshot.RootElement.GetProperty("graphs").EnumerateArray().ToArray();
            var libraryGraph = Assert.Single(graphs, graph =>
                graph.GetProperty("project").GetString() == "src/Library/Library.csproj");
            var parentNode = Assert.Single(libraryGraph.GetProperty("nodes").EnumerateArray(), node =>
                node.GetProperty("name").GetString() == "depgraph.parent");
            Assert.Equal("central", parentNode.GetProperty("versionManagement").GetString());
            Assert.NotEqual(JsonValueKind.Null, parentNode.GetProperty("directConstraint").ValueKind);
            Assert.Contains(libraryGraph.GetProperty("edges").EnumerateArray(), edge =>
                edge.GetProperty("source").GetString() == "depgraph.parent/1.0.0" &&
                edge.GetProperty("target").GetString() == "depgraph.child/1.0.0" &&
                edge.GetProperty("constraint").GetString() == "[1.0.0]");

            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                new RepositoryAnalyzer().AnalyzeAsync(root, "missing.sln", false));
            Assert.Equal(generatedReport, await File.ReadAllTextAsync(reportPath));

            var appPath = Path.Combine(root, "src", "App", "App.csproj");
            var project = await File.ReadAllTextAsync(appPath);
            await File.WriteAllTextAsync(appPath, project.Replace("</Project>",
                """<Target Name="FailRestore" BeforeTargets="CollectPackageReferences"><Error Text="Deliberate restore failure" /></Target></Project>"""));
            var failure = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
                new RepositoryAnalyzer().AnalyzeAsync(root, null, false));
            Assert.Contains("Deliberate restore failure", failure.Message);
            Assert.Equal(generatedReport, await File.ReadAllTextAsync(reportPath));
            using var failedSnapshot = JsonDocument.Parse(await File.ReadAllTextAsync(
                Path.Combine(reportDirectory.FullName, "failed-resolution-snapshot.json")));
            Assert.Equal("failed", failedSnapshot.RootElement.GetProperty("restoreStatus").GetString());
            Assert.Equal("unavailable", failedSnapshot.RootElement.GetProperty("coverage").GetString());
            Assert.Empty(failedSnapshot.RootElement.GetProperty("graphs").EnumerateArray());
            Assert.Equal(successfulSnapshot, await File.ReadAllTextAsync(snapshotPath));
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    private static void CreateRepository(string root, string extension)
    {
        var feed = Directory.CreateDirectory(Path.Combine(root, "feed"));
        var app = Directory.CreateDirectory(Path.Combine(root, "src", "App"));
        var library = Directory.CreateDirectory(Path.Combine(root, "src", "Library"));
        var compilation = CSharpCompilation.Create("Example.Child",
            [CSharpSyntaxTree.ParseText("namespace Example.Child { public class Widget { } }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assembly = new MemoryStream();
        var emit = compilation.Emit(assembly);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        AddPackage(Path.Combine(feed.FullName, "depgraph.child.1.0.0.nupkg"), "depgraph.child", null, assembly.ToArray());
        AddPackage(Path.Combine(feed.FullName, "depgraph.parent.1.0.0.nupkg"), "depgraph.parent", "depgraph.child", null);

        File.WriteAllText(Path.Combine(root, "NuGet.Config"),
            """<configuration><packageSources><clear /><add key="local" value="./feed" /></packageSources><config><add key="globalPackagesFolder" value="./cache" /></config></configuration>""");
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"),
            """<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include="depgraph.parent" Version="1.0.0" /></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(app.FullName, "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Library.csproj" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(library.FullName, "Library.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup><PackageReference Include="depgraph.parent" /></ItemGroup></Project>""");
        File.WriteAllText(Path.Combine(app.FullName, "Program.cs"),
            """public class App { public Example.Child.Widget Value = new(); public string Text = "depgraph.child private-value"; }""");
        File.WriteAllText(Path.Combine(library.FullName, "Library.cs"), "public class Library { }");
        var solution = extension == ".slnx"
            ? """<Solution><Project Path="src/App/App.csproj" /><Project Path="src/Library/Library.csproj" /></Solution>"""
            : """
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
        File.WriteAllText(Path.Combine(root, $"Example{extension}"), solution);
    }

    private static void AddPackage(string path, string id, string? dependency, byte[]? assembly)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry($"{id}.nuspec").Open()))
        {
            var dependencies = dependency is null
                ? ""
                : $"<dependencies><group targetFramework=\"net10.0\"><dependency id=\"{dependency}\" version=\"[1.0.0]\" /></group></dependencies>";
            writer.Write($"""<?xml version="1.0"?><package><metadata><id>{id}</id><version>1.0.0</version><authors>DepGraph</authors><description>Test package</description>{dependencies}</metadata></package>""");
        }
        if (assembly is not null)
        {
            using var output = archive.CreateEntry("lib/net10.0/Example.Child.dll").Open();
            output.Write(assembly);
        }
    }
}
