using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DepGraph.Core.Tests;

public sealed class SlnxAnalysisIntegrationTests
{
    [Theory(Skip = "Repository analysis is being rebuilt.")]
    [InlineData(".sln")]
    [InlineData(".slnx")]
    public async Task AnalyzeAsync_IncludesProjectReferencesPackagesAndNugetWhy(string extension)
    {
        var repository = Directory.CreateTempSubdirectory("depgraph solution ");
        try
        {
            await using var auditServer = new LocalAuditServer();
            var root = repository.FullName;
            Directory.CreateDirectory(Path.Combine(root, "feed"));
            Directory.CreateDirectory(Path.Combine(root, "src", "App"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Library"));
            for (var index = 0; index < 25; index++)
                File.WriteAllText(Path.Combine(root, "src", "App", $"File{index}.cs"), "");
            File.WriteAllText(Path.Combine(root, "src", "App", "File0.cs"),
                """internal static class Config { public const string Value = "depgraph.test.sample secret-value"; }""");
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
                $"""
                <configuration>
                  <packageSources><clear /><add key="local" value="./feed" /></packageSources>
                  <auditSources><clear /><add key="audit" value="{auditServer.Url}index.json" allowInsecureConnections="true" /></auditSources>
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
            if (extension == ".slnx")
                File.WriteAllText(Path.Combine(root, ".depgraph", "config.json"), """{"latestStableLookup":true}""");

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
            Assert.Contains("Checking known vulnerabilities using configured NuGet audit sources...", progress);
            Assert.DoesNotContain(progress, message => message.StartsWith("Vulnerability check incomplete:", StringComparison.Ordinal));
            Assert.Equal("Writing package knowledge and analysis report...", progress[^1]);
            Assert.False(reportExistedDuringNugetWhy);
            Assert.Equal(solutionName, analysis.Solution);
            Assert.Contains(analysis.ProjectReferences!, reference =>
                reference.SourceProject == "App" && reference.TargetProject == "Library");
            Assert.Equal(2, analysis.Packages.Count);
            Assert.NotNull(analysis.VulnerabilityAudit);
            Assert.Null(analysis.VulnerabilityAudit.Error);
            Assert.Contains(analysis.VulnerabilityAudit.Findings, finding =>
                finding.PackageId == "depgraph.test.child" && finding.Framework == "net10.0");
            using (var graphData = JsonDocument.Parse(new RepositoryReporter().GenerateGraphData(root)))
            {
                var findings = graphData.RootElement.GetProperty("vulnerabilityAudit").GetProperty("findings");
                Assert.Contains(findings.EnumerateArray(), finding =>
                    finding.GetProperty("packageId").GetString() == "depgraph.test.sample" &&
                    finding.GetProperty("severity").GetString() == "High");
            }
            var profile = Assert.Single(analysis.Packages, package => package.PackageId == "depgraph.test.sample");
            Assert.Equal("1.0.0", profile.ResolvedVersion);
            Assert.Contains("App", profile.DirectProjects);
            Assert.Contains(profile.UsageHits, hit => hit.Symbol.Contains("secret-value", StringComparison.Ordinal));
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
                Assert.Contains("[complete NuGet why output](references/dependency-paths.md)", skill);
                Assert.Contains("`net10.0` | `1.0.0`", skill);
                Assert.Contains(packageId == "depgraph.test.sample" ? "ADV-SAMPLE" : "ADV-CHILD", skill);
                Assert.Contains(packageId == "depgraph.test.sample" ? "`High`" : "`Critical`", skill);
                Assert.Contains(extension == ".slnx"
                    ? "Latest Stable: `1.0.0` (source: `local`"
                    : "Latest Stable: Unknown: latest stable version lookup is disabled.", skill);
                Assert.DoesNotContain("Outdated knowledge", skill);
                var details = await File.ReadAllTextAsync(
                    Path.Combine(root, ".depgraph", "knowledge", packageId, "references", "dependency-paths.md"));
                var usage = await File.ReadAllTextAsync(
                    Path.Combine(root, ".depgraph", "knowledge", packageId, "references", "usage.md"));
                var vulnerabilityDetails = await File.ReadAllTextAsync(
                    Path.Combine(root, ".depgraph", "knowledge", packageId, "references", "vulnerabilities.md"));
                Assert.Contains(packageId == "depgraph.test.sample" ? "ADV-SAMPLE" : "ADV-CHILD", vulnerabilityDetails);
                if (packageId == "depgraph.test.sample")
                {
                    Assert.Contains("File0.cs:1", usage);
                    Assert.Contains("low-string-literal", usage);
                    Assert.DoesNotContain("secret-value", usage);
                    Assert.DoesNotContain("secret-value", skill);
                }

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
                        Assert.Contains(plainLine, details);
                }
                var escapeIndex = details.IndexOf("\u001b[", StringComparison.Ordinal);
                Assert.True(escapeIndex < 0, escapeIndex < 0 ? "" :
                    string.Join(" ", details.Skip(escapeIndex).Take(20).Select(character => ((int)character).ToString("X2"))));
                if (packageId == "depgraph.test.child")
                    Assert.Contains("depgraph.test.sample", details);
            }
            if (extension == ".slnx")
            {
                var configPath = Path.Combine(root, "NuGet.Config");
                var config = await File.ReadAllTextAsync(configPath);
                await File.WriteAllTextAsync(configPath, config.Replace("index.json", "missing.json"));
                var retryProgress = new List<string>();
                await new RepositoryAnalyzer().AnalyzeAsync(root, null, false, retryProgress.Add);
                var failedSkill = await File.ReadAllTextAsync(Path.Combine(existingKnowledge, "SKILL.md"));
                var failedAnalysis = AnalysisDocument.Parse(await File.ReadAllBytesAsync(reportPath));
                Assert.NotNull(failedAnalysis.VulnerabilityAudit?.Error);
                Assert.Empty(failedAnalysis.VulnerabilityAudit.Findings);
                Assert.Contains(retryProgress, message => message.StartsWith("Vulnerability check incomplete:", StringComparison.Ordinal));
                Assert.Contains("Check incomplete", failedSkill);
                Assert.Contains("Unknown: the vulnerability check did not complete", failedSkill);
                var vulnerabilitySection = failedSkill.Split("## Known vulnerability advisories")[1]
                    .Split("## Analysis limitations")[0];
                Assert.DoesNotContain("ADV-SAMPLE", vulnerabilitySection);
            }
        }
        finally
        {
            repository.Delete(recursive: true);
        }
    }

    private sealed class LocalAuditServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        public string Url { get; }

        public LocalAuditServer()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _loop = ServeAsync();
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (HttpListenerException) when (!_listener.IsListening) { break; }
                catch (ObjectDisposedException) when (!_listener.IsListening) { break; }
                var response = context.Request.Url?.AbsolutePath switch
                {
                    "/index.json" => $$"""{"version":"3.0.0","resources":[{"@id":"{{Url}}vuln.json","@type":"VulnerabilityInfo/6.7.0"}]}""",
                    "/vuln.json" => $$"""[{"@name":"base","@id":"{{Url}}page.json","@updated":"2026-01-01T00:00:00Z"}]""",
                    "/page.json" => """
                        {
                          "depgraph.test.sample": [{"url":"https://example.test/ADV-SAMPLE","severity":2,"versions":"[1.0.0,2.0.0)"}],
                          "depgraph.test.child": [{"url":"https://example.test/ADV-CHILD","severity":3,"versions":"[1.0.0,2.0.0)"}]
                        }
                        """,
                    _ => null
                };
                context.Response.StatusCode = response is null ? 404 : 200;
                context.Response.ContentType = "application/json";
                var bytes = Encoding.UTF8.GetBytes(response ?? "{}");
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _loop;
        }
    }
}
