namespace DepGraph.Core.Tests;

public sealed class RepositoryAnalyzerScaffoldTests
{
    [Fact]
    public async Task AnalyzeAsync_DelegatesToSourceAnalyzerAndWritesReport()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-orchestrator-");
        var sourceAnalyzer = new RecordingSourceAnalyzer();
        var analyzer = new RepositoryAnalyzer(sourceAnalyzer);
        try
        {
            await analyzer.AnalyzeAsync(root.FullName, "Example.sln", false);

            Assert.Equal(root.FullName, sourceAnalyzer.RootDirectory);
            Assert.Equal("Example.sln", sourceAnalyzer.EntryPoint);
            var report = AnalysisDocument.Parse(await File.ReadAllBytesAsync(
                Path.Combine(root.FullName, ".depgraph", "reports", "analysis.json")));
            Assert.False(report.PackageContextAvailable);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnalyzeAsync_WritesSkillsAndPreservesLegacyFiles()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-skill-scaffold-");
        try
        {
            var reports = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph", "reports"));
            var report = Path.Combine(reports.FullName, "analysis.json");
            await File.WriteAllTextAsync(report, "previous report");
            var package = new EvidencePackage("nuget:example", "nuget", "Example",
                new("unavailable", []), new("unavailable", []));
            var analyzer = new RepositoryAnalyzer(new RecordingSourceAnalyzer([package]));

            var oldDirectory = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph", "knowledge", "Example"));
            var oldSkill = Path.Combine(oldDirectory.FullName, "SKILL.md");
            await File.WriteAllTextAsync(oldSkill, "user content");
            await analyzer.AnalyzeAsync(root.FullName, null, false);

            var skill = await File.ReadAllTextAsync(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget", "example", "SKILL.md"));
            Assert.Contains("# Package: `Example`", skill);
            Assert.Contains("lookup_osv_advisories", skill);
            Assert.Contains("(../_solution.md)", skill);
            Assert.True(File.Exists(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget", "_solution.md")));
            Assert.Equal("user content", await File.ReadAllTextAsync(oldSkill));
            Assert.False(AnalysisDocument.Parse(await File.ReadAllBytesAsync(report)).PackageContextAvailable);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnalyzeAsync_PreflightsAllDestinationsBeforeWriting()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-preflight-");
        try
        {
            var first = new EvidencePackage("nuget:first", "nuget", "First",
                new("unavailable", []), new("unavailable", []));
            var second = new EvidencePackage("nuget:second", "nuget", "Second",
                new("unavailable", []), new("unavailable", []));
            var destination = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget", "second"));
            await File.WriteAllTextAsync(Path.Combine(destination.FullName, "SKILL.md"), "user content");
            var analyzer = new RepositoryAnalyzer(new RecordingSourceAnalyzer([first, second]));

            await Assert.ThrowsAsync<IOException>(() => analyzer.AnalyzeAsync(root.FullName, null, false));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget", "first")));
            Assert.False(File.Exists(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget", "_solution.md")));
            Assert.Equal("user content", await File.ReadAllTextAsync(Path.Combine(destination.FullName, "SKILL.md")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AnalyzeAsync_PreflightsSharedFilesBeforeWritingSkills()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-shared-preflight-");
        try
        {
            var first = new EvidencePackage("nuget:first", "nuget", "First", new("complete", []), new("complete", []));
            var second = new EvidencePackage("npm:second", "npm", "second", new("complete", []), new("complete", []));
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph", "knowledge", "npm"));
            var sharedPath = Path.Combine(directory.FullName, "_solution.md");
            await File.WriteAllTextAsync(sharedPath, "user content");

            await Assert.ThrowsAsync<IOException>(() =>
                new RepositoryAnalyzer(new RecordingSourceAnalyzer([first, second])).AnalyzeAsync(root.FullName, null, false));
            Assert.False(Directory.Exists(Path.Combine(root.FullName, ".depgraph", "knowledge", "nuget")));
            Assert.Equal("user content", await File.ReadAllTextAsync(sharedPath));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task AnalyzeAsync_PropagatesSourceAnalyzerFailure()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new RepositoryAnalyzer(new FailingSourceAnalyzer()).AnalyzeAsync("repository", null, false));

        Assert.Contains("failed", error.Message);
    }

    [Fact]
    public async Task DisabledSnapshotsLeaveExistingSuccessAndFailureEvidenceUnchanged()
    {
        var root = Directory.CreateTempSubdirectory("depgraph-snapshot-privacy-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, ".depgraph"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "privacy.json"),
                """{"osvLookupEnabled":true,"osvDownloadEnabled":false,"resolutionSnapshotsEnabled":false}""");
            var reports = Directory.CreateDirectory(Path.Combine(directory.FullName, "reports"));
            var successPath = Path.Combine(reports.FullName, "resolution-snapshot.json");
            var failurePath = Path.Combine(reports.FullName, "failed-resolution-snapshot.json");
            await File.WriteAllTextAsync(successPath, "old success");
            await File.WriteAllTextAsync(failurePath, "old failure");
            var progress = new List<string>();
            await new RepositoryAnalyzer(new RecordingSourceAnalyzer(includeSnapshot: true))
                .AnalyzeAsync(root.FullName, null, false, progress.Add);
            Assert.Equal("old success", await File.ReadAllTextAsync(successPath));
            Assert.True(File.Exists(Path.Combine(reports.FullName, "analysis.json")));
            Assert.Contains(progress, message => message.Contains("may be stale", StringComparison.Ordinal));
            await Assert.ThrowsAsync<RestoreFailedException>(() =>
                new RepositoryAnalyzer(new RestoreFailureSourceAnalyzer()).AnalyzeAsync(root.FullName, null, false));
            Assert.Equal("old failure", await File.ReadAllTextAsync(failurePath));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("python")]
    [InlineData("typescript")]
    public async Task LanguageAnalyzers_ExplicitlyReportThatTheyAreNotImplemented(string language)
    {
        ISourceAnalyzer analyzer = language switch
        {
            "python" => new PythonAnalyzer(),
            "typescript" => new TypeScriptAnalyzer(),
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };

        await Assert.ThrowsAsync<NotImplementedException>(() => analyzer.AnalyzeAsync("repository", null, null));
    }

    private sealed class RecordingSourceAnalyzer(IReadOnlyList<EvidencePackage>? packages = null, bool includeSnapshot = false) : ISourceAnalyzer
    {
        public string? RootDirectory { get; private set; }
        public string? EntryPoint { get; private set; }

        public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress)
        {
            RootDirectory = rootDirectory;
            EntryPoint = entryPoint;
            return Task.FromResult(new AnalysisEvidence(
                1, new(DateTimeOffset.UtcNow, "Example.sln", [new("test", "test", null)]),
                new("complete", []), new("complete", []), new("complete", packages ?? []),
                new("unavailable", []), [])
            {
                ResolutionSnapshot = includeSnapshot
                    ? new(1, DateTimeOffset.UtcNow, "Example.sln", "complete", "success", 0, [], [], [], [])
                    : null
            });
        }
    }

    private sealed class FailingSourceAnalyzer : ISourceAnalyzer
    {
        public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress) =>
            throw new InvalidOperationException("Analysis failed.");
    }

    private sealed class RestoreFailureSourceAnalyzer : ISourceAnalyzer
    {
        public Task<AnalysisEvidence> AnalyzeAsync(string rootDirectory, string? entryPoint, Action<string>? progress) =>
            throw new RestoreFailedException(Path.Combine(rootDirectory, "Example.sln"), 1, "failed", "", []);
    }
}
