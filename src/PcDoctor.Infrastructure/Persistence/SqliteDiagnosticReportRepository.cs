using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Infrastructure.Persistence;

/// <summary>
/// История диагностики в SQLite. Результаты хранятся в JSON в нейтральном виде
/// (ключи локализации и значения), поэтому отображаются на текущем языке интерфейса.
/// </summary>
public sealed class SqliteDiagnosticReportRepository(SqliteConnectionFactory connectionFactory) : IDiagnosticReportRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task SaveAsync(DiagnosticReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        await using var connection = await connectionFactory.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            """
            INSERT INTO diagnostic_runs (started_utc, completed_utc, score, results_json)
            VALUES (@StartedUtc, @CompletedUtc, @Score, @ResultsJson);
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
            """
            SELECT started_utc AS StartedUtc, completed_utc AS CompletedUtc, score AS Score, results_json AS ResultsJson
            FROM diagnostic_runs ORDER BY id DESC LIMIT 1;
            """).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var results = JsonSerializer.Deserialize<List<CheckResult>>(row.ResultsJson, JsonOptions) ?? [];
        return new DiagnosticReport(
            DateTimeOffset.Parse(row.StartedUtc, CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(row.CompletedUtc, CultureInfo.InvariantCulture),
            new HealthScore(Math.Clamp((int)row.Score, HealthScore.Min, HealthScore.Max)),
            results);
    }

    private static string ToText(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private sealed class RunRow
    {
        public string StartedUtc { get; set; } = string.Empty;

        public string CompletedUtc { get; set; } = string.Empty;

        public long Score { get; set; }

        public string ResultsJson { get; set; } = string.Empty;
    }
}
