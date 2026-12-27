using Microsoft.Data.Sqlite;

namespace DepGraph.Api.Integrations;

internal sealed record IntegrationState(
    IReadOnlyList<IntegrationConnection> Connections, string? ActiveId, long Revision = 0);

internal sealed class IntegrationWriteConflictException() :
    Exception("Integrations changed in another dashboard. Reload the page before trying again.");

internal interface IIntegrationStore
{
    Task<IntegrationState> LoadAsync(CancellationToken cancellationToken);
    Task<IntegrationState> SaveAsync(IntegrationState state, CancellationToken cancellationToken);
}

internal sealed class SqliteIntegrationStore(string repository) : IIntegrationStore
{
    private const string LegacyId = "legacy-ollama";
    private readonly string _path = Path.Combine(repository, ".depgraph", "integrations.db");

    public async Task<IntegrationState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
            return new IntegrationState([], null);
        await using var connection = OpenConnection(SqliteOpenMode.ReadOnly);
        await connection.OpenAsync(cancellationToken);
        var version = await VersionAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        if (version == 1)
        {
            command.CommandText = "SELECT enabled, model, endpoint FROM ollama WHERE id = 1";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return new IntegrationState([], null);
            var enabled = reader.GetInt64(0) switch
            {
                0 => false,
                1 => true,
                _ => throw new InvalidDataException("Invalid enabled value in the integrations database.")
            };
            var settings = OllamaIntegrationService.Validate(new UpdateOllamaIntegrationRequest(
                enabled, reader.GetString(1), reader.GetString(2)));
            return new IntegrationState(
                [new IntegrationConnection(LegacyId, "ollama", null, settings.Model, settings.Endpoint)],
                enabled ? LegacyId : null);
        }
        if (version != 2)
            throw new InvalidDataException($"Unsupported integrations database version: {version}.");
        command.CommandText = "SELECT id, type, name, model, endpoint FROM connections ORDER BY rowid";
        var connections = new List<IntegrationConnection>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var item = new IntegrationConnection(reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.GetString(4));
                OllamaIntegrationService.ValidateConnection(item);
                connections.Add(item);
            }
        }
        command.CommandText = "SELECT active_id, revision FROM integration_state WHERE id = 1";
        await using var stateReader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await stateReader.ReadAsync(cancellationToken))
            throw new InvalidDataException("Integration state is missing from the integrations database.");
        var activeId = stateReader.IsDBNull(0) ? null : stateReader.GetString(0);
        var revision = stateReader.GetInt64(1);
        if (activeId is not null && !connections.Any(item => item.Id == activeId))
            throw new InvalidDataException("The active integration is missing from the integrations database.");
        return new IntegrationState(connections, activeId, revision);
    }

    public async Task<IntegrationState> SaveAsync(IntegrationState state, CancellationToken cancellationToken)
    {
        await using var connection = OpenConnection(SqliteOpenMode.ReadWriteCreate);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (version is 0 or 1)
        {
            command.CommandText = """
                CREATE TABLE connections (
                    id TEXT PRIMARY KEY, type TEXT NOT NULL, name TEXT,
                    model TEXT NOT NULL, endpoint TEXT NOT NULL
                );
                CREATE TABLE integration_state (
                    id INTEGER PRIMARY KEY CHECK (id = 1), active_id TEXT, revision INTEGER NOT NULL
                );
                PRAGMA user_version = 2;
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (version == 1)
            {
                command.CommandText = "DROP TABLE ollama";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        else if (version != 2)
            throw new InvalidDataException($"Unsupported integrations database version: {version}.");
        if (version == 2)
        {
            command.CommandText = "SELECT revision FROM integration_state WHERE id = 1";
            var storedRevision = await command.ExecuteScalarAsync(cancellationToken);
            if (storedRevision is null or DBNull)
                throw new InvalidDataException("Integration state is missing from the integrations database.");
            if (Convert.ToInt64(storedRevision) != state.Revision)
                throw new IntegrationWriteConflictException();
        }
        else if (state.Revision != 0)
            throw new IntegrationWriteConflictException();
        command.CommandText = "DELETE FROM connections; DELETE FROM integration_state;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        foreach (var item in state.Connections)
        {
            command.Parameters.Clear();
            command.CommandText = "INSERT INTO connections (id, type, name, model, endpoint) VALUES ($id, $type, $name, $model, $endpoint)";
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$type", item.Type);
            command.Parameters.AddWithValue("$name", (object?)item.Name ?? DBNull.Value);
            command.Parameters.AddWithValue("$model", item.Model);
            command.Parameters.AddWithValue("$endpoint", item.Endpoint);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        command.Parameters.Clear();
        command.CommandText = "INSERT INTO integration_state (id, active_id, revision) VALUES (1, $active, $revision)";
        command.Parameters.AddWithValue("$active", (object?)state.ActiveId ?? DBNull.Value);
        command.Parameters.AddWithValue("$revision", checked(state.Revision + 1));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return state with { Revision = state.Revision + 1 };
    }

    private SqliteConnection OpenConnection(SqliteOpenMode mode) => new(new SqliteConnectionStringBuilder
    {
        DataSource = _path,
        Mode = mode,
        Pooling = false
    }.ToString());

    private static async Task<int> VersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }
}
