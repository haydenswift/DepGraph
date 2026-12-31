using System.IO.Compression;
using System.Net;
using System.Text;
using DepGraph.Api.Privacy;

namespace DepGraph.Core.Tests;

public sealed class PrivacyServiceTests
{
    [Fact]
    public async Task DownloadsRequireOptInAndUseOnlyTheFixedBulkUrl()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-osv-settings-");
        try
        {
            var handler = new FakeHandler { Body = Archive("""{"id":"GHSA-test","affected":[]}""") };
            using var client = new HttpClient(handler);
            var service = new PrivacyService(repository.FullName, client);
            var initial = await service.GetAsync(default);
            Assert.True(initial.Settings.OsvLookupEnabled);
            Assert.False(initial.Settings.OsvDownloadEnabled);
            Assert.False(initial.DatasetAvailable);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshAsync(default));
            Assert.Empty(handler.Requests);

            await service.SaveAsync(new PrivacySettings(false, true), default);
            var reopened = new PrivacyService(repository.FullName, client);
            var saved = await reopened.GetAsync(default);
            Assert.False(saved.Settings.OsvLookupEnabled);
            Assert.True(saved.Settings.OsvDownloadEnabled);
            var result = await reopened.RefreshAsync(default);
            Assert.True(result.DatasetAvailable);
            Assert.NotNull(result.DatasetUpdatedAt);
            var request = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip", request.Uri);

            var original = await File.ReadAllBytesAsync(Path.Combine(repository.FullName, ".depgraph", "osv", "nuget.zip"));
            handler.Body = Archive("not json");
            await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => reopened.RefreshAsync(default));
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(repository.FullName, ".depgraph", "osv", "nuget.zip")));
        }
        finally { repository.Delete(recursive: true); }
    }

    [Fact]
    public async Task InvalidSettingsDoNotEnableDownloads()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-osv-invalid-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "privacy.json"), """{"osvDownloadEnabled":true}""");
            var handler = new FakeHandler();
            using var client = new HttpClient(handler);
            var service = new PrivacyService(repository.FullName, client);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.RefreshAsync(default));
            Assert.Empty(handler.Requests);
        }
        finally { repository.Delete(recursive: true); }
    }

    [Fact]
    public async Task LegacySettingsUseExistingBehaviorAndNewControlsPersist()
    {
        var repository = Directory.CreateTempSubdirectory("depgraph-privacy-migration-");
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(repository.FullName, ".depgraph"));
            var path = Path.Combine(directory.FullName, "privacy.json");
            await File.WriteAllTextAsync(path, """{"osvLookupEnabled":false,"osvDownloadEnabled":true}""");
            using var client = new HttpClient(new FakeHandler());
            var service = new PrivacyService(repository.FullName, client);
            var old = (await service.GetAsync(default)).Settings;
            Assert.False(old.OsvLookupEnabled);
            Assert.True(old.ResolutionSnapshotsEnabled);
            Assert.True(old.ExternalNugetCacheEnabled);
            Assert.True(old.McpRemediationEnabled);
            var changed = old with
            {
                ResolutionSnapshotsEnabled = false,
                ExternalNugetCacheEnabled = false,
                McpRemediationEnabled = false
            };
            await service.SaveAsync(changed, default);
            Assert.Equal(changed, (await new PrivacyService(repository.FullName, client).GetAsync(default)).Settings);
            await File.WriteAllTextAsync(path,
                """{"osvLookupEnabled":true,"osvDownloadEnabled":false,"mcpRemediationEnabled":"false"}""");
            await Assert.ThrowsAsync<InvalidDataException>(() => service.GetAsync(default));
        }
        finally { repository.Delete(recursive: true); }
    }

    private static byte[] Archive(string record)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("advisory.json").Open(), Encoding.UTF8))
            writer.Write(record);
        return buffer.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public byte[] Body { get; set; } = [];
        public List<(HttpMethod Method, string? Uri)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
        }
    }
}
