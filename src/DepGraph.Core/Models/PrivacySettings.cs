using System.Text.Json;

namespace DepGraph.Core;

public sealed record PrivacySettings(
    bool OsvLookupEnabled = true,
    bool OsvDownloadEnabled = false,
    bool ResolutionSnapshotsEnabled = true,
    bool ExternalNugetCacheEnabled = true,
    bool McpDependencyPathsEnabled = true,
    bool McpAdvisoryLookupEnabled = true,
    bool McpResolutionComparisonEnabled = true,
    bool McpShippingInspectionEnabled = true,
    bool McpRemediationEnabled = true)
{
    public static async Task<PrivacySettings> ReadAsync(string repository, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(repository, ".depgraph", "privacy.json");
        FileStream stream;
        try { stream = File.OpenRead(path); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        await using (stream)
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidSettings();
            return new PrivacySettings().ApplyUpdate(root);
        }
    }

    public PrivacySettings ApplyUpdate(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw InvalidSettings();
        return new PrivacySettings(
            RequiredBoolean(root, "osvLookupEnabled"),
            RequiredBoolean(root, "osvDownloadEnabled"),
            OptionalBoolean(root, "resolutionSnapshotsEnabled", ResolutionSnapshotsEnabled),
            OptionalBoolean(root, "externalNugetCacheEnabled", ExternalNugetCacheEnabled),
            OptionalBoolean(root, "mcpDependencyPathsEnabled", McpDependencyPathsEnabled),
            OptionalBoolean(root, "mcpAdvisoryLookupEnabled", McpAdvisoryLookupEnabled),
            OptionalBoolean(root, "mcpResolutionComparisonEnabled", McpResolutionComparisonEnabled),
            OptionalBoolean(root, "mcpShippingInspectionEnabled", McpShippingInspectionEnabled),
            OptionalBoolean(root, "mcpRemediationEnabled", McpRemediationEnabled));
    }

    private static bool RequiredBoolean(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) ? Boolean(value) : throw InvalidSettings();

    private static bool OptionalBoolean(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) ? Boolean(value) : fallback;

    private static bool Boolean(JsonElement value) =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw InvalidSettings();

    private static InvalidDataException InvalidSettings() =>
        new("Privacy settings are invalid. Correct or remove .depgraph/privacy.json.");
}
