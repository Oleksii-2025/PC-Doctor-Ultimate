using System.Globalization;
using Dapper;
using Microsoft.Extensions.Logging;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Применяет недостающие миграции по порядку, каждую в своей транзакции.
/// </summary>
public sealed partial class DatabaseMigrator : IDatabaseInitializer
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<DatabaseMigrator> _logger;
    private readonly IReadOnlyList<Migration> _migrations;

    public DatabaseMigrator(SqliteConnectionFactory connectionFactory, ILogger<DatabaseMigrator> logger)
        : this(connectionFactory, logger, Migrations.All)
    {
    }

    internal DatabaseMigrator(
        SqliteConnectionFactory connectionFactory,
        ILogger<DatabaseMigrator> logger,
        IReadOnlyList<Migration> migrations)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
        _migrations = [.. migrations.OrderBy(m => m.Version)];
    }

    public async Task<int> InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS schema_version (
                version     INTEGER NOT NULL PRIMARY KEY,
                name        TEXT NOT NULL,
                applied_utc TEXT NOT NULL
            );
            """).ConfigureAwait(false);

        var current = await connection
            .ExecuteScalarAsync<int>("SELECT COALESCE(MAX(version), 0) FROM schema_version;")
            .ConfigureAwait(false);

        foreach (var migration in _migrations.Where(m => m.Version > current))
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await connection.ExecuteAsync(migration.Sql, transaction: transaction).ConfigureAwait(false);
            await connection.ExecuteAsync(
                "INSERT INTO schema_version (version, name, applied_utc) VALUES (@Version, @Name, @AppliedUtc);",
                new
                {
                    migration.Version,
                    migration.Name,
                    AppliedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                },
                transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            LogMigrationApplied(_logger, migration.Version, migration.Name);
            current = migration.Version;
        }

        LogSchemaReady(_logger, current);
        return current;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied database migration {Version}: {Name}")]
    private static partial void LogMigrationApplied(ILogger logger, int version, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Database schema is at version {Version}")]
    private static partial void LogSchemaReady(ILogger logger, int version);
}
