using System.Globalization;
using Dapper;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Журнал изменяющих действий в таблице audit_log (создана миграцией 1).
/// </summary>
public sealed class SqliteAuditLog(SqliteConnectionFactory connectionFactory, TimeProvider timeProvider) : IAuditLog
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            """
            INSERT INTO audit_log (timestamp_utc, category, action, target, outcome, details)
            VALUES (@TimestampUtc, @Category, @Action, @Target, @Outcome, @Details);
            """,
            new
            {
                TimestampUtc = timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
                entry.Category,
                entry.Action,
                entry.Target,
                entry.Outcome,
                entry.Details,
            }).ConfigureAwait(false);
    }
}
