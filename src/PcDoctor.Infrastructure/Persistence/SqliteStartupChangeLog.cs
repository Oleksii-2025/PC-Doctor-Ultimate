using System.Globalization;
using Dapper;
using PcDoctor.Core.Startup;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Журнал изменений автозагрузки (таблица startup_changes): прежнее и новое значение отметки
/// StartupApproved для каждого изменения — данные для восстановления исходного состояния.
/// </summary>
public sealed class SqliteStartupChangeLog(SqliteConnectionFactory connectionFactory) : IStartupChangeLog
{
    public async Task SaveAsync(StartupChangeRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            """
            INSERT INTO startup_changes (timestamp_utc, entry_id, source, name, command, action, previous_approval, new_approval)
            VALUES (@TimestampUtc, @EntryId, @Source, @Name, @Command, @Action, @PreviousApproval, @NewApproval);
            """,
            new
            {
                TimestampUtc = record.TimestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                record.EntryId,
                Source = record.Source.ToString(),
                record.Name,
                record.Command,
                record.Action,
                record.PreviousApproval,
                record.NewApproval,
            }).ConfigureAwait(false);
    }

    public async Task<StartupChangeRecord?> FindOriginalAsync(string entryId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(entryId);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QueryFirstOrDefaultAsync<Row>(
            """
            SELECT timestamp_utc AS TimestampUtc, entry_id AS EntryId, source AS Source, name AS Name, command AS Command,
                   action AS Action, previous_approval AS PreviousApproval, new_approval AS NewApproval
            FROM startup_changes WHERE entry_id = @entryId ORDER BY id ASC LIMIT 1;
            """,
            new { entryId }).ConfigureAwait(false);

        return row is null
            ? null
            : new StartupChangeRecord(
                row.EntryId,
                Enum.TryParse<StartupSource>(row.Source, out var source) ? source : StartupSource.RunUser,
                row.Name,
                row.Command,
                row.Action,
                row.PreviousApproval,
                row.NewApproval ?? [],
                DateTimeOffset.Parse(row.TimestampUtc, CultureInfo.InvariantCulture));
    }

    private sealed class Row
    {
        public string TimestampUtc { get; set; } = string.Empty;

        public string EntryId { get; set; } = string.Empty;

        public string Source { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Command { get; set; } = string.Empty;

        public string Action { get; set; } = string.Empty;

        public byte[]? PreviousApproval { get; set; }

        public byte[]? NewApproval { get; set; }
    }
}
