using System.Globalization;
using Dapper;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.Infrastructure.Persistence;

public sealed class SqliteSettingsStore(SqliteConnectionFactory connectionFactory) : ISettingsStore
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection
            .ExecuteScalarAsync<string?>("SELECT value FROM app_settings WHERE key = @key;", new { key })
            .ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            """
            INSERT INTO app_settings (key, value, updated_utc) VALUES (@key, @value, @updatedUtc)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;
            """,
            new { key, value, updatedUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) })
            .ConfigureAwait(false);
    }
}
