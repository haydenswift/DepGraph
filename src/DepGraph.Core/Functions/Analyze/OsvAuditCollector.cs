using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace DepGraph.Core;

internal static partial class OsvAuditCollector
{
    private const long MaxArchive = 32 * 1024 * 1024;
    private const long MaxEntry = 2 * 1024 * 1024;
    private const long MaxTotal = 128 * 1024 * 1024;
    private const string Source = "Local OSV NuGet dataset";

    [GeneratedRegex(@"^(?<core>[0-9]+(?:\.[0-9]+){0,3})(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AdvisoryIdPattern();

    internal static async Task<NuGetVulnerabilityAudit> CheckAsync(string root, AnalysisEvidence evidence)
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var settings = Path.Combine(root, ".depgraph", "privacy.json");
        var path = Path.Combine(root, ".depgraph", "osv", "nuget.zip");
        try
        {
            if (!await IsLookupEnabledAsync(settings))
                return new(checkedAt, 0, [], "Local OSV lookups are disabled in Privacy & sources.", Source);

            var projects = evidence.Projects.Items.ToDictionary(project => project.Id, StringComparer.Ordinal);
            var resolutions = new Dictionary<string, List<Resolution>>(StringComparer.OrdinalIgnoreCase);
            var incomplete = evidence.Packages.Status != "complete" || evidence.Projects.Status != "complete";
            foreach (var package in evidence.Packages.Items.Where(package => package.Ecosystem.Equals("nuget", StringComparison.OrdinalIgnoreCase)))
            {
                if (package.Resolutions.Status != "complete")
                    incomplete = true;
                foreach (var item in package.Resolutions.Items)
                {
                    if (!projects.TryGetValue(item.ProjectId, out var project) || project.Path is null ||
                        item.Target is null || item.Version is null || ParseVersion(item.Version) is not { } parsed)
                    {
                        incomplete = true;
                        continue;
                    }
                    if (!resolutions.TryGetValue(package.Name, out var values))
                        resolutions[package.Name] = values = [];
                    values.Add(new(package.Name, item.Version, project.Path, item.Target, parsed));
                }
            }

            await using var stream = File.OpenRead(path);
            if (stream.Length > MaxArchive)
                throw new InvalidDataException("The OSV archive exceeds the size limit.");
            var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count is 0 or > 20000 ||
                archive.Entries.Any(entry => !entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || entry.Length > MaxEntry) ||
                archive.Entries.Sum(entry => entry.Length) > MaxTotal)
                throw new InvalidDataException("The OSV archive has an invalid or oversized structure.");

            var findings = new List<VulnerabilityFinding>();
            foreach (var file in archive.Entries)
            {
                await using var recordStream = file.Open();
                using var document = await JsonDocument.ParseAsync(recordStream);
                var record = document.RootElement;
                if (record.ValueKind != JsonValueKind.Object ||
                    !record.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String ||
                    idElement.GetString() is not { Length: > 0 and <= 200 } id || !AdvisoryIdPattern().IsMatch(id) ||
                    !record.TryGetProperty("affected", out var affected) || affected.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("The OSV dataset contains an invalid advisory.");
                if (record.TryGetProperty("withdrawn", out var withdrawn))
                {
                    if (withdrawn.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException("The OSV dataset contains an invalid withdrawal.");
                    continue;
                }

                var entries = new Dictionary<string, List<JsonElement>>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in affected.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !item.TryGetProperty("package", out var package) || package.ValueKind != JsonValueKind.Object ||
                        !package.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                        !package.TryGetProperty("ecosystem", out var ecosystem) || ecosystem.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException("The OSV dataset contains an invalid affected package.");
                    var packageName = name.GetString()!;
                    if (ecosystem.GetString() != "NuGet" || !resolutions.ContainsKey(packageName))
                        continue;
                    if (!entries.TryGetValue(packageName, out var list))
                        entries[packageName] = list = [];
                    list.Add(item);
                }

                foreach (var (name, items) in entries)
                foreach (var resolution in resolutions[name])
                {
                    var match = Match(resolution.Parsed, items);
                    if (match == MatchResult.Unknown)
                        incomplete = true;
                    else if (match == MatchResult.Affected)
                        findings.Add(new(resolution.Package, resolution.Version, resolution.Project, resolution.Target,
                            Severity(record), new Uri($"https://osv.dev/vulnerability/{Uri.EscapeDataString(id)}")));
                }
            }
            return new(checkedAt, 1, findings.Distinct().ToArray(),
                incomplete ? "Some package resolutions or advisory ranges could not be assessed." : null,
                Source, modified);
        }
        catch (FileNotFoundException)
        {
            return new(checkedAt, 0, [], "No local OSV NuGet dataset is available. Refresh it in Privacy & sources.", Source);
        }
        catch (DirectoryNotFoundException)
        {
            return new(checkedAt, 0, [], "No local OSV NuGet dataset is available. Refresh it in Privacy & sources.", Source);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return new(checkedAt, 0, [], $"Local OSV check failed: {exception.Message}", Source);
        }
    }

    private static async Task<bool> IsLookupEnabledAsync(string path)
    {
        FileStream stream;
        try { stream = File.OpenRead(path); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        await using (stream)
        {
            using var settings = await JsonDocument.ParseAsync(stream);
            var root = settings.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("osvLookupEnabled", out var lookup) ||
                lookup.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !root.TryGetProperty("osvDownloadEnabled", out var download) ||
                download.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Privacy settings are invalid.");
            return lookup.GetBoolean();
        }
    }

    private static string Severity(JsonElement record)
    {
        if (record.TryGetProperty("database_specific", out var database) &&
            database.ValueKind == JsonValueKind.Object &&
            database.TryGetProperty("severity", out var severity) &&
            severity.ValueKind == JsonValueKind.String &&
            severity.GetString() is { Length: > 0 and <= 100 } value)
            return value;
        return "Not specified";
    }

    internal enum MatchResult { Affected, NotMatched, Unknown }
    internal sealed record ParsedVersion(NuGetVersion Value, bool HasRevision);
    private sealed record Resolution(string Package, string Version, string Project, string Target, ParsedVersion Parsed);

    internal static ParsedVersion? ParseVersion(string value)
    {
        if (value.Length > 256)
            return null;
        var match = VersionPattern().Match(value);
        if (!match.Success)
            return null;
        var core = match.Groups["core"].Value.Split('.');
        foreach (var part in core)
            if (!ValidNumber(part))
                return null;
        foreach (var label in match.Groups["pre"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries))
            if (label.All(char.IsAsciiDigit) && !ValidNumber(label))
                return null;
        return NuGetVersion.TryParse(value, out var version)
            ? new ParsedVersion(version, core.Length == 4 && core[3] != "0")
            : null;
    }

    private static bool ValidNumber(string value) =>
        (value.Length == 1 || value[0] != '0') &&
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    internal static MatchResult Match(ParsedVersion version, IEnumerable<JsonElement> entries)
    {
        var uncertain = false;
        var evaluated = false;
        foreach (var entry in entries)
        {
            if ((entry.TryGetProperty("versions", out var versions) && versions.ValueKind != JsonValueKind.Array) ||
                (entry.TryGetProperty("ranges", out var ranges) && ranges.ValueKind != JsonValueKind.Array))
            {
                uncertain = true;
                continue;
            }
            if (versions.ValueKind == JsonValueKind.Array)
                foreach (var raw in versions.EnumerateArray())
                {
                    var parsed = raw.ValueKind == JsonValueKind.String ? ParseVersion(raw.GetString()!) : null;
                    if (parsed is null)
                        uncertain = true;
                    else if (Compare(version, parsed) == 0)
                        return MatchResult.Affected;
                }
            if (ranges.ValueKind != JsonValueKind.Array || ranges.GetArrayLength() == 0)
                uncertain = true;
            else
                foreach (var range in ranges.EnumerateArray())
                {
                    var result = MatchRange(version, range);
                    if (result == MatchResult.Affected)
                        return result;
                    if (result == MatchResult.Unknown)
                        uncertain = true;
                    else
                        evaluated = true;
                }
        }
        return evaluated && !uncertain ? MatchResult.NotMatched : MatchResult.Unknown;
    }

    private static MatchResult MatchRange(ParsedVersion version, JsonElement range)
    {
        if (range.ValueKind != JsonValueKind.Object ||
            !range.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String ||
            typeElement.GetString() is not ("ECOSYSTEM" or "SEMVER") ||
            (typeElement.GetString() == "SEMVER" && version.HasRevision) ||
            !range.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array ||
            events.GetArrayLength() == 0)
            return MatchResult.Unknown;
        var type = typeElement.GetString();
        ParsedVersion? start = null;
        ParsedVersion? previous = null;
        var startAtZero = false;
        var previousAtZero = false;
        var matched = false;
        var uncertain = false;
        foreach (var item in events.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return MatchResult.Unknown;
            var properties = item.EnumerateObject().ToArray();
            if (properties.Length != 1 || properties[0].Name is not ("introduced" or "fixed" or "last_affected" or "limit") ||
                properties[0].Value.ValueKind != JsonValueKind.String)
                return MatchResult.Unknown;
            var kind = properties[0].Name;
            var raw = properties[0].Value.GetString()!;
            var point = ParseVersion(raw);
            if (point is null || (type == "SEMVER" && point.HasRevision) ||
                (previous is not null && !previousAtZero && Compare(point, previous) < 0))
                return MatchResult.Unknown;
            if (kind == "introduced")
            {
                if (start is not null)
                    return MatchResult.Unknown;
                start = point;
                startAtZero = raw == "0";
                previousAtZero = startAtZero;
            }
            else
            {
                if (start is null)
                    return MatchResult.Unknown;
                if ((startAtZero || Compare(version, start) >= 0) &&
                    (kind == "last_affected" ? Compare(version, point) <= 0 : Compare(version, point) < 0))
                    matched = true;
                if (kind == "limit" && Compare(version, point) >= 0)
                    uncertain = true;
                start = null;
                previousAtZero = false;
            }
            previous = point;
        }
        if (start is not null && (startAtZero || Compare(version, start) >= 0))
            matched = true;
        return matched ? MatchResult.Affected : uncertain ? MatchResult.Unknown : MatchResult.NotMatched;
    }

    private static int Compare(ParsedVersion left, ParsedVersion right) =>
        VersionComparer.VersionRelease.Compare(left.Value, right.Value);
}
