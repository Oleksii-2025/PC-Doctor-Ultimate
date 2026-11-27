using System.Data;
using System.Globalization;
using System.Text;
using Dapper;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Журнал изменяющих действий в таблице audit_log (создана миграцией 1): запись, чтение с фильтрами и очистка.
/// Схема таблицы не меняется; старые записи читаются как есть.
/// </summary>
public sealed class SqliteAuditLog(SqliteConnectionFactory connectionFactory, TimeProvider timeProvider) : IAuditLog, IActionLogStore
{
    private const char LikeEscape = '\\';

    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await InsertAsync(connection, null, entry).ConfigureAwait(false);
    }

    public async Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, ActionLogQuery.MaxLimit);

        var (where, parameters) = BuildFilter(query);
        var order = query.NewestFirst ? "DESC" : "ASC";
        parameters.Add("Limit", query.Limit);

        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        var total = await connection.ExecuteScalarAsync<int>(
            new CommandDefinition($"SELECT COUNT(*) FROM audit_log{where};", parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
        var rows = await connection.QueryAsync<Row>(
            new CommandDefinition(
                $"""
                SELECT id AS Id, timestamp_utc AS TimestampUtc, category AS Category, action AS Action,
                       target AS Target, outcome AS Outcome, details AS Details
                FROM audit_log{where}
                ORDER BY timestamp_utc {order}, id {order}
                LIMIT @Limit;
                """,
                parameters,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

        return new ActionLogPage([.. rows.Select(ToRecord)], total);
    }

    public async Task<int> ClearAsync(Func<int, AuditEntry> createMarker, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(createMarker);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Только таблица журнала: история проверок, настройки, журнал автозагрузки и файлы резервных копий не затрагиваются.
        var deleted = await connection.ExecuteAsync(
            new CommandDefinition("DELETE FROM audit_log;", transaction: transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Если запись об очистке не создалась, транзакция откатывается и журнал остаётся прежним.
        var marker = createMarker(deleted) ?? throw new InvalidOperationException("Clear marker entry must not be null.");
        await InsertAsync(connection, transaction, marker).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    private Task<int> InsertAsync(IDbConnection connection, IDbTransaction? transaction, AuditEntry entry) =>
        connection.ExecuteAsync(
            """
            INSERT INTO audit_log (timestamp_utc, category, action, target, outcome, details)
            VALUES (@TimestampUtc, @Category, @Action, @Target, @Outcome, @Details);
            """,
            new
            {
                TimestampUtc = FormatTimestamp(timeProvider.GetUtcNow()),
                entry.Category,
                entry.Action,
                entry.Target,
                entry.Outcome,
                entry.Details,
            },
            transaction);

    /// <summary>Тот же формат, что используется при записи: ISO 8601 в UTC — строки сравниваются в хронологическом порядке.</summary>
    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static (string Where, DynamicParameters Parameters) BuildFilter(ActionLogQuery query)
    {
        var conditions = new List<string>();
        var parameters = new DynamicParameters();

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            conditions.Add("category = @Category");
            parameters.Add("Category", query.Category);
        }

        if (!string.IsNullOrWhiteSpace(query.Outcome))
        {
            conditions.Add("outcome = @Outcome");
            parameters.Add("Outcome", query.Outcome);
        }

        if (query.FromUtc is { } from)
        {
            conditions.Add("timestamp_utc >= @FromUtc");
            parameters.Add("FromUtc", FormatTimestamp(from));
        }

        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            conditions.Add(
                $"""
                (category LIKE @Search ESCAPE '{LikeEscape}' OR action LIKE @Search ESCAPE '{LikeEscape}'
                 OR IFNULL(target, '') LIKE @Search ESCAPE '{LikeEscape}' OR IFNULL(details, '') LIKE @Search ESCAPE '{LikeEscape}')
                """);
            parameters.Add("Search", $"%{EscapeLike(query.SearchText.Trim())}%");
        }

        var where = conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions);
        return (where, parameters);
    }

    /// <summary>Символы шаблона LIKE ищутся буквально.</summary>
    internal static string EscapeLike(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '%' or '_' or LikeEscape)
            {
                builder.Append(LikeEscape);
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static ActionLogRecord ToRecord(Row row) =>
        new(
            row.Id,
            DateTimeOffset.TryParse(row.TimestampUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp) ? timestamp : null,
            row.Category ?? string.Empty,
            row.Action ?? string.Empty,
            row.Target,
            row.Outcome ?? string.Empty,
            row.Details);

    /// <summary>Строка таблицы как есть; столбцы NOT NULL на всякий случай читаются как допускающие null.</summary>
    private sealed record Row(long Id, string? TimestampUtc, string? Category, string? Action, string? Target, string? Outcome, string? Details);
}
