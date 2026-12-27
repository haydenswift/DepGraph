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

/// <summary>A saved AI connection.</summary>
public sealed record IntegrationConnection(string Id, string Type, string? Name, string Model, string Endpoint);

/// <summary>Saved connections and the effective AI configuration.</summary>
public sealed record IntegrationListResponse(
    IReadOnlyList<IntegrationConnection> Connections, string? ActiveId,
    OllamaSettings? Active, bool CommandLineOverride);

/// <summary>Connection details to create or update.</summary>
public sealed record SaveIntegrationRequest(string? Type, string? Name, string? Model, string? Endpoint);

internal sealed record OllamaCommandLineOverride(string? Model, string Endpoint);

internal interface IOllamaIntegrationService
{
    OllamaIntegrationResponse Get();
    Task<OllamaIntegrationResponse> SaveAsync(UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken);
    Task<OllamaConnectionResponse> TestAsync(UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken);
    IntegrationListResponse GetConnections();
    Task<IntegrationConnection> CreateAsync(SaveIntegrationRequest request, CancellationToken cancellationToken);
    Task<IntegrationConnection> UpdateAsync(string id, SaveIntegrationRequest request, CancellationToken cancellationToken);
    Task<IntegrationListResponse> ActivateAsync(string? id, CancellationToken cancellationToken);
}

internal sealed class OllamaIntegrationService(
    IIntegrationStore store, DashboardState dashboard, HttpClient client,
    IntegrationState initial, OllamaCommandLineOverride? commandLine) : IOllamaIntegrationService
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private IntegrationState _state = initial;
    private OllamaCommandLineOverride? _commandLine = commandLine;

    public OllamaIntegrationResponse Get()
    {
        lock (_sync)
        {
            var selected = _state.Connections.FirstOrDefault(item => item.Id == _state.ActiveId)
                ?? _state.Connections.FirstOrDefault();
            var saved = selected is null ? null : ToSettings(selected, selected.Id == _state.ActiveId);
            var effective = Resolve(ActiveSettings(_state), _commandLine);
            return new OllamaIntegrationResponse(saved, effective is { Enabled: true } ? effective : null,
                _commandLine is not null);
        }
    }

    public IntegrationListResponse GetConnections()
    {
        lock (_sync)
        {
            var effective = Resolve(ActiveSettings(_state), _commandLine);
            return new IntegrationListResponse(_state.Connections.ToArray(), _state.ActiveId,
                effective is { Enabled: true } ? effective : null, _commandLine is not null);
        }
    }

    public async Task<OllamaIntegrationResponse> SaveAsync(
        UpdateOllamaIntegrationRequest request, CancellationToken cancellationToken)
    {
        var settings = Validate(request);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            IntegrationState next;
            OllamaCommandLineOverride? currentCommandLine;
            lock (_sync)
            {
                var existing = _state.Connections.FirstOrDefault(item => item.Id == _state.ActiveId)
                    ?? _state.Connections.FirstOrDefault();
                var connection = new IntegrationConnection(existing?.Id ?? Guid.NewGuid().ToString("N"),
                    "ollama", existing?.Name, settings.Model, settings.Endpoint);
                next = _state with
                {
                    Connections = _state.Connections.Where(item => item.Id != connection.Id).Append(connection).ToArray(),
                    ActiveId = settings.Enabled ? connection.Id : null
                };
                currentCommandLine = _commandLine;
            }
            await CommitAsync(next, currentCommandLine, cancellationToken);
            return Get();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IntegrationConnection> CreateAsync(SaveIntegrationRequest request, CancellationToken cancellationToken)
    {
        var connection = ValidateConnection(new IntegrationConnection(Guid.NewGuid().ToString("N"),
            request.Type ?? "", request.Name, request.Model ?? "", request.Endpoint ?? ""));
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            IntegrationState next;
            lock (_sync)
                next = _state with
                {
                    Connections = _state.Connections.Append(connection).ToArray(), ActiveId = connection.Id
                };
            await CommitAsync(next, null, cancellationToken);
            return connection;
        }
        finally { _writeLock.Release(); }
    }

    public async Task<IntegrationConnection> UpdateAsync(
        string id, SaveIntegrationRequest request, CancellationToken cancellationToken)
    {
        var connection = ValidateConnection(new IntegrationConnection(id, request.Type ?? "",
            request.Name, request.Model ?? "", request.Endpoint ?? ""));
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            IntegrationState next;
            OllamaCommandLineOverride? currentCommandLine;
            lock (_sync)
            {
                if (!_state.Connections.Any(item => item.Id == id))
                    throw new KeyNotFoundException("Connection not found.");
                next = _state with
                {
                    Connections = _state.Connections.Select(item => item.Id == id ? connection : item).ToArray()
                };
                currentCommandLine = _commandLine;
            }
            await CommitAsync(next, currentCommandLine, cancellationToken);
            return connection;
        }
        finally { _writeLock.Release(); }
    }

    public async Task<IntegrationListResponse> ActivateAsync(string? id, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            IntegrationState next;
            lock (_sync)
            {
                if (id is not null && !_state.Connections.Any(item => item.Id == id))
                    throw new KeyNotFoundException("Connection not found.");
                next = _state with { ActiveId = id };
            }
            await CommitAsync(next, null, cancellationToken);
            return GetConnections();
        }
        finally { _writeLock.Release(); }
    }

    private async Task CommitAsync(
        IntegrationState next, OllamaCommandLineOverride? nextCommandLine, CancellationToken cancellationToken)
    {
        var effective = Resolve(ActiveSettings(next), nextCommandLine);
        var provider = effective is { Enabled: true }
            ? new OllamaProvider(new Uri(effective.Endpoint), effective.Model, client)
            : null;
        IntegrationState persisted;
        try
        {
            persisted = await store.SaveAsync(next, cancellationToken);
        }
        catch (IntegrationWriteConflictException)
        {
            var latest = await store.LoadAsync(cancellationToken);
            lock (_sync)
            {
                var previous = Resolve(ActiveSettings(_state), _commandLine);
                var current = Resolve(ActiveSettings(latest), _commandLine);
                if (previous != current)
                    dashboard.SetProvider(current is { Enabled: true }
                        ? new OllamaProvider(new Uri(current.Endpoint), current.Model, client)
                        : null);
                _state = latest;
            }
            throw;
        }
        lock (_sync)
        {
            if (Resolve(ActiveSettings(_state), _commandLine) != effective)
                dashboard.SetProvider(provider);
            _state = persisted;
            _commandLine = nextCommandLine;
        }
    }

    private static OllamaSettings? ActiveSettings(IntegrationState state)
    {
        var selected = state.Connections.FirstOrDefault(item => item.Id == state.ActiveId);
        return selected is null ? null : ToSettings(selected, true);
    }

    private static OllamaSettings ToSettings(IntegrationConnection item, bool enabled) =>
        new(enabled, item.Model, item.Endpoint);

    internal static IntegrationConnection ValidateConnection(IntegrationConnection connection)
    {
        if (connection.Type != "ollama")
            throw new ArgumentException("Unsupported integration type.");
        if (connection.Name?.Trim().Length > 200)
            throw new ArgumentException("The connection name must be at most 200 characters.");
        var settings = Validate(new UpdateOllamaIntegrationRequest(true, connection.Model, connection.Endpoint));
        return connection with
        {
            Name = string.IsNullOrWhiteSpace(connection.Name) ? null : connection.Name.Trim(),
            Model = settings.Model,
            Endpoint = settings.Endpoint
        };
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
