using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace DepGraph.Api.Privacy;

internal sealed record PrivacySettings(bool OsvLookupEnabled, bool OsvDownloadEnabled);
internal sealed record PrivacyStatus(PrivacySettings Settings, bool DatasetAvailable, DateTimeOffset? DatasetUpdatedAt);

internal sealed class PrivacyService(string repository, HttpClient httpClient)
{
    internal const string SourceUrl = "https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip";
    private const long MaxArchiveBytes = 32 * 1024 * 1024;
    private readonly string _directory = Path.Combine(repository, ".depgraph");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string SettingsPath => Path.Combine(_directory, "privacy.json");
    private string ArchivePath => Path.Combine(_directory, "osv", "nuget.zip");

    public async Task<PrivacyStatus> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { return await GetStatusAsync(cancellationToken); }
        finally { _gate.Release(); }
    }

    public async Task<PrivacyStatus> SaveAsync(PrivacySettings settings, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, $".privacy-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken);
                File.Move(temporary, SettingsPath, true);
            }
            finally { File.Delete(temporary); }
            return await GetStatusAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<PrivacyStatus> RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!(await ReadSettingsAsync(cancellationToken)).OsvDownloadEnabled)
                throw new InvalidOperationException("OSV dataset downloads are disabled in Privacy & sources.");

            var directory = Path.GetDirectoryName(ArchivePath)!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, $".nuget-{Guid.NewGuid():N}.tmp");
            try
            {
                using var response = await httpClient.GetAsync(SourceUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"OSV returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                if (response.Content.Headers.ContentLength > MaxArchiveBytes)
                    throw new InvalidDataException("The OSV archive exceeds the download size limit.");
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int count;
                    while ((count = await input.ReadAsync(buffer, cancellationToken)) != 0)
                    {
                        total += count;
                        if (total > MaxArchiveBytes)
                            throw new InvalidDataException("The OSV archive exceeds the download size limit.");
                        await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    }
                }
                using (var archive = ZipFile.OpenRead(temporary))
                {
                    if (archive.Entries.Count is 0 or > 20000 ||
                        archive.Entries.Any(entry => !entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                            || entry.Length > 2 * 1024 * 1024) ||
                        archive.Entries.Sum(entry => entry.Length) > 128 * 1024 * 1024)
                        throw new InvalidDataException("The OSV archive does not contain advisory JSON records.");
                    foreach (var entry in archive.Entries)
                    {
                        await using var entryStream = entry.Open();
                        using var advisory = await JsonDocument.ParseAsync(entryStream, cancellationToken: cancellationToken);
                        var record = advisory.RootElement;
                        if (record.ValueKind != JsonValueKind.Object ||
                            !record.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                            !record.TryGetProperty("affected", out var affected) || affected.ValueKind != JsonValueKind.Array)
                            throw new InvalidDataException("The OSV archive contains an invalid advisory.");
                    }
                }
                File.Move(temporary, ArchivePath, true);
            }
            finally { File.Delete(temporary); }
            return await GetStatusAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task<PrivacyStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var settings = await ReadSettingsAsync(cancellationToken);
        var file = new FileInfo(ArchivePath);
        return new PrivacyStatus(settings, file.Exists, file.Exists ? file.LastWriteTimeUtc : null);
    }

    private async Task<PrivacySettings> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        FileStream stream;
        try { stream = File.OpenRead(SettingsPath); }
        catch (FileNotFoundException) { return new PrivacySettings(true, false); }
        catch (DirectoryNotFoundException) { return new PrivacySettings(true, false); }
        await using (stream)
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("osvLookupEnabled", out var lookup) ||
                lookup.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("osvDownloadEnabled", out var download) ||
                download.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Privacy settings are invalid. Correct or remove .depgraph/privacy.json.");
            return new PrivacySettings(lookup.GetBoolean(), download.GetBoolean());
        }
    }
}
