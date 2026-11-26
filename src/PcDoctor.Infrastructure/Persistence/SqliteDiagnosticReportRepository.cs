using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// История диагностики в SQLite. Результаты хранятся в JSON в нейтральном виде
/// (ключи локализации и значения на момент проверки), поэтому старые проверки
/// показываются без пересчёта, а тексты — на текущем языке интерфейса.
/// </summary>
public sealed class SqliteDiagnosticReportRepository(SqliteConnectionFactory connectionFactory) : IDiagnosticReportRepository
{
    private const string SelectColumns =
        "id AS Id, started_utc AS StartedUtc, completed_utc AS CompletedUtc, score AS Score, results_json AS ResultsJson, report_path AS ReportPath";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<long> SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO diagnostic_runs (started_utc, completed_utc, score, results_json)
            VALUES (@StartedUtc, @CompletedUtc, @Score, @ResultsJson);
            SELECT last_insert_rowid();
            """,
            new
            {
                StartedUtc = ToText(report.StartedUtc),
                CompletedUtc = ToText(report.CompletedUtc),
                Score = report.Score.Value,
                ResultsJson = JsonSerializer.Serialize(report.Results, JsonOptions),
            }).ConfigureAwait(false);
    }

    public async Task<DiagnosticReport?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<RunRow>(
            $"SELECT {SelectColumns} FROM diagnostic_runs ORDER BY id DESC LIMIT 1;").ConfigureAwait(false);
        return row is null ? null : ToRun(row).Report;
    }

    public async Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<RunRow>(
            $"SELECT {SelectColumns} FROM diagnostic_runs ORDER BY completed_utc DESC, id DESC;").ConfigureAwait(false);
        return [.. rows.Select(ToRun)];
    }

    public async Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<RunRow>(
            $"SELECT {SelectColumns} FROM diagnostic_runs WHERE id = @id;", new { id }).ConfigureAwait(false);
        return row is null ? null : ToRun(row);
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteAsync("DELETE FROM diagnostic_runs WHERE id = @id;", new { id }).ConfigureAwait(false) > 0;
    }

    public async Task SetReportPathAsync(long id, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync("UPDATE diagnostic_runs SET report_path = @path WHERE id = @id;", new { id, path }).ConfigureAwait(false);
    }

    private static StoredDiagnosticRun ToRun(RunRow row)
    {
        var results = JsonSerializer.Deserialize<List<CheckResult>>(row.ResultsJson, JsonOptions) ?? [];
        var report = new DiagnosticReport(
            DateTimeOffset.Parse(row.StartedUtc, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.CompletedUtc, CultureInfo.InvariantCulture),
            new HealthScore(Math.Clamp((int)row.Score, HealthScore.Min, HealthScore.Max)),
            results);
        return new StoredDiagnosticRun(row.Id, report, row.ReportPath);
    }

    private static string ToText(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private sealed class RunRow
    {
        public long Id { get; set; }

        public string StartedUtc { get; set; } = string.Empty;

        public string CompletedUtc { get; set; } = string.Empty;

        public long Score { get; set; }

        public string ResultsJson { get; set; } = string.Empty;

        public string? ReportPath { get; set; }
    }
}
