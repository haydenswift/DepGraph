using System.Text;
using System.Text.Json;
using DepGraph.AI;

namespace DepGraph.Api.Integrations;

/// <summary>Ollama settings saved for this repository.</summary>
public sealed record OllamaSettings(bool Enabled, string Model, string Endpoint);

/// <summary>Saved and currently active Ollama settings.</summary>
public sealed record OllamaIntegrationResponse(
    OllamaSettings? Saved, OllamaSettings? Active, bool CommandLineOverride);

/// <summary>Ollama settings to save or test.</summary>
public sealed record UpdateOllamaIntegrationRequest(bool? Enabled, string? Model, string? Endpoint);

/// <summary>Results of checking the Ollama model inventory, without inference.</summary>
public sealed record OllamaConnectionResponse(bool ServerReachable, bool ModelAvailable, bool InferenceTested);

internal sealed record OllamaCommandLineOverride(string? Model, string Endpoint);

internal interface IOllamaIntegrationService
{
    OllamaIntegrationResponse Get();
    Task<OllamaIntegrationResponse> SaveAsync(UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken);
    Task<OllamaConnectionResponse> TestAsync(UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken);
}

internal sealed class OllamaIntegrationService(
    IIntegrationStore store, DashboardState dashboard, HttpClient client,
    OllamaSettings? saved, OllamaCommandLineOverride? commandLine) : IOllamaIntegrationService
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private OllamaSettings? _saved = saved;

    public OllamaIntegrationResponse Get()
    {
        lock (_sync)
        {
            var effective = Resolve(_saved, commandLine);
            return new OllamaIntegrationResponse(_saved, effective is { Enabled: true } ? effective : null,
                commandLine is not null);
        }
    }

    public async Task<OllamaIntegrationResponse> SaveAsync(
        UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken)
    {
        var settings = Validate(request);
        var effective = Resolve(settings, commandLine);
        var provider = effective is { Enabled: true }
            ? new OllamaProvider(new Uri(effective.Endpoint), effective.Model, client)
            : null;
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await store.SaveAsync(settings, cancellationToken);
            lock (_sync)
            {
                if (Resolve(_saved, commandLine) != effective)
                    dashboard.SetProvider(provider);
                _saved = settings;
                return Get();
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    internal static OllamaSettings? Resolve(OllamaSettings? saved, OllamaCommandLineOverride? commandLine)
    {
        if (commandLine is null)
            return saved;
        if (commandLine.Model is not null)
            return new OllamaSettings(true, commandLine.Model, commandLine.Endpoint);
        return saved is null ? null : saved with { Endpoint = commandLine.Endpoint };
    }

    public async Task<OllamaConnectionResponse> TestAsync(
        UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken)
    {
        var settings = Validate(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync(new Uri(new Uri(settings.Endpoint), "/api/tags"),
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        const int maxCharacters = 1_000_000;
        if (response.Content.Headers.ContentLength > maxCharacters * 4L)
            throw new InvalidDataException("The Ollama model inventory is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[4096];
        var text = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (text.Length + read > maxCharacters)
                throw new InvalidDataException("The Ollama model inventory is too large.");
            text.Append(buffer, 0, read);
        }
        using var document = JsonDocument.Parse(text.ToString());
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("models", out var models) ||
            models.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Ollama returned an invalid model inventory.");
        var name = settings.Model;
        var expected = name.LastIndexOf(':') > name.LastIndexOf('/') ? name : $"{name}:latest";
        var available = models.EnumerateArray().Any(item =>
            item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty("name", out var property) && property.ValueKind == JsonValueKind.String &&
            (property.GetString() == name || property.GetString() == expected));
        return new OllamaConnectionResponse(true, available, false);
    }

    internal static OllamaSettings Validate(UpdateOllamaIntegrationRequest request)
    {
        if (request.Enabled is null)
            throw new ArgumentException("Specify whether the integration is enabled.");
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Trim().Length > 200)
            throw new ArgumentException("Enter a model name of at most 200 characters.");
        if (string.IsNullOrWhiteSpace(request.Endpoint) || request.Endpoint.Length > 2048 ||
            !Uri.TryCreate(request.Endpoint.Trim(), UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttp || endpoint.Host != "127.0.0.1" ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment))
            throw new ArgumentException("The endpoint must be an HTTP URL on 127.0.0.1 without credentials, query, or fragment.");
        if (endpoint.AbsolutePath == "/")
            endpoint = new Uri(endpoint, "/v1/chat/completions");
        return new OllamaSettings(request.Enabled.Value, request.Model.Trim(), endpoint.ToString());
    }
}
