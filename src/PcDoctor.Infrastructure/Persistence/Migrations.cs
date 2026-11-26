namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// Версионированная миграция схемы. Применённые миграции никогда не изменяются —
/// любое изменение схемы оформляется новой миграцией.
/// </summary>
internal sealed record Migration(int Version, string Name, string Sql);

internal static class Migrations
{
    public static IReadOnlyList<Migration> All { get; } =
    [
        new(1, "Initial schema: settings and audit log", """
            CREATE TABLE app_settings (
                key          TEXT NOT NULL PRIMARY KEY,
                value        TEXT NOT NULL,
                updated_utc  TEXT NOT NULL
            );

            -- Журнал всех изменяющих действий: что сделано, над чем и с каким результатом.
            CREATE TABLE audit_log (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc  TEXT NOT NULL,
                category       TEXT NOT NULL,
                action         TEXT NOT NULL,
                target         TEXT NULL,
                outcome        TEXT NOT NULL,
                details        TEXT NULL
            );

            CREATE INDEX ix_audit_log_timestamp ON audit_log (timestamp_utc);
            """),

        new(2, "Diagnostic runs history", """
            CREATE TABLE diagnostic_runs (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                started_utc    TEXT NOT NULL,
                completed_utc  TEXT NOT NULL,
                score          INTEGER NOT NULL,
                results_json   TEXT NOT NULL
            );

            CREATE INDEX ix_diagnostic_runs_completed ON diagnostic_runs (completed_utc);
            """),

        new(3, "Startup changes journal", """
            -- Каждое изменение автозагрузки: прежнее и новое значение отметки StartupApproved.
            -- Сами записи автозагрузки не изменяются; этих данных достаточно для восстановления.
            CREATE TABLE startup_changes (
                id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc      TEXT NOT NULL,
                entry_id           TEXT NOT NULL,
                source             TEXT NOT NULL,
                name               TEXT NOT NULL,
                command            TEXT NOT NULL,
                action             TEXT NOT NULL,
                previous_approval  BLOB NULL,
                new_approval       BLOB NOT NULL
            );

            CREATE INDEX ix_startup_changes_entry ON startup_changes (entry_id, id);
            """),

        new(4, "Report path for diagnostic runs", """
            -- Только добавление столбца: существующая история сохраняется без изменений.
            ALTER TABLE diagnostic_runs ADD COLUMN report_path TEXT NULL;
            """),
    ];
}
