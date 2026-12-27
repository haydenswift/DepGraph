using Microsoft.Data.Sqlite;

namespace DepGraph.Api.Integrations;

internal interface IIntegrationStore
{
    Task<OllamaSettings?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(OllamaSettings settings, CancellationToken cancellationToken);
}

internal sealed class SqliteIntegrationStore(string repository) : IIntegrationStore
{
    private readonly string _path = Path.Combine(repository, ".depgraph", "integrations.db");

    public async Task<OllamaSettings?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
            return null;
        await using var connection = OpenConnection(SqliteOpenMode.ReadOnly);
        await connection.OpenAsync(cancellationToken);
        await CheckVersionAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT enabled, model, endpoint FROM ollama WHERE id = 1";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;
        var enabled = reader.GetInt64(0) switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Invalid enabled value in the integrations database.")
        };
        return OllamaIntegrationService.Validate(new UpdateOllamaIntegrationRequest(
            enabled, reader.GetString(1), reader.GetString(2)));
    }

    public async Task SaveAsync(OllamaSettings settings, CancellationToken cancellationToken)
    {
        await using var connection = OpenConnection(SqliteOpenMode.ReadWriteCreate);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (version == 0)
        {
            command.CommandText = """
                CREATE TABLE ollama (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    enabled INTEGER NOT NULL CHECK (enabled IN (0, 1)),
                    model TEXT NOT NULL,
                    endpoint TEXT NOT NULL
                );
                PRAGMA user_version = 1;
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        else if (version != 1)
            throw new InvalidDataException($"Unsupported integrations database version: {version}.");
        command.CommandText = """
            INSERT INTO ollama (id, enabled, model, endpoint) VALUES (1, $enabled, $model, $endpoint)
            ON CONFLICT(id) DO UPDATE SET enabled = excluded.enabled, model = excluded.model, endpoint = excluded.endpoint;
            """;
        command.Parameters.AddWithValue("$enabled", settings.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$model", settings.Model);
        command.Parameters.AddWithValue("$endpoint", settings.Endpoint);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private SqliteConnection OpenConnection(SqliteOpenMode mode) => new(new SqliteConnectionStringBuilder
    {
        DataSource = _path,
        Mode = mode,
        Pooling = false
    }.ToString());

    private static async Task CheckVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        if (version != 1)
            throw new InvalidDataException($"Unsupported integrations database version: {version}.");
    }
}
