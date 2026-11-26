using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Core.Reports;
using PcDoctor.Infrastructure.Persistence;
using PcDoctor.Infrastructure.Reports;
using UglyToad.PdfPig;

namespace PcDoctor.Infrastructure.Tests.Reports;

/// <summary>История в отдельной временной базе данных — настоящая история не затрагивается.</summary>
public sealed class DiagnosticHistoryRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _temp = new();
    private readonly string _databasePath;

    public DiagnosticHistoryRepositoryTests()
    {
        _databasePath = Path.Combine(_temp.Path, "history.db");
    }

    public void Dispose() => _temp.Dispose();

    private async Task<SqliteDiagnosticReportRepository> OpenAsync()
    {
        var factory = new SqliteConnectionFactory(_databasePath);
        await new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance).InitializeAsync();
        return new SqliteDiagnosticReportRepository(factory);
    }

    private static DiagnosticReport Report(DateTimeOffset completed, int score) =>
        new(completed.AddSeconds(-2.5), completed, new HealthScore(score),
            [MemoryRules.Evaluate(32L << 30, 5L << 30), DiskSpaceRules.Evaluate("C:", 100L << 30, 3L << 30, true)]);

    [Fact]
    public async Task List_ReturnsNewestFirst_WithIds()
    {
        var repository = await OpenAsync();
        var a = await repository.SaveAsync(Report(T0, 90));
        var b = await repository.SaveAsync(Report(T0.AddDays(2), 60));
        var c = await repository.SaveAsync(Report(T0.AddDays(1), 75));

        var runs = await repository.ListAsync();

        Assert.Equal([b, c, a], runs.Select(r => r.Id));
        Assert.All(runs, r => Assert.Null(r.ReportPath));
    }

    [Fact]
    public async Task Get_ReturnsExactlyStoredData()
    {
        var repository = await OpenAsync();
        var stored = Report(T0, 61);
        var id = await repository.SaveAsync(stored);

        var run = await repository.GetAsync(id);

        Assert.NotNull(run);
        Assert.Equal(61, run.Report.Score.Value);
        Assert.Equal(stored.StartedUtc, run.Report.StartedUtc);
        Assert.Equal(TimeSpan.FromSeconds(2.5), run.Report.Duration);
        Assert.Equal(stored.Results.Select(r => (r.TitleKey, r.Severity, r.Subject)), run.Report.Results.Select(r => (r.TitleKey, r.Severity, r.Subject)));
        Assert.Equal(stored.Results[0].Values, run.Report.Results[0].Values);
    }

    [Fact]
    public async Task Delete_RemovesOnlyOneRun()
    {
        var repository = await OpenAsync();
        var keep = await repository.SaveAsync(Report(T0, 90));
        var remove = await repository.SaveAsync(Report(T0.AddDays(1), 50));

        Assert.True(await repository.DeleteAsync(remove));
        Assert.False(await repository.DeleteAsync(remove));

        Assert.Equal([keep], (await repository.ListAsync()).Select(r => r.Id));
    }

    [Fact]
    public async Task ReportPath_IsStored()
    {
        var repository = await OpenAsync();
        var id = await repository.SaveAsync(Report(T0, 90));

        await repository.SetReportPathAsync(id, @"D:\Reports\Отчёт é.pdf");

        Assert.Equal(@"D:\Reports\Отчёт é.pdf", (await repository.GetAsync(id))!.ReportPath);
    }

    [Fact]
    public async Task History_SurvivesApplicationRestart()
    {
        var first = await OpenAsync();
        var id = await first.SaveAsync(Report(T0, 77));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // «Перезапуск»: новая фабрика соединений, новая миграция, новое хранилище.
        var second = await OpenAsync();

        Assert.Equal(77, (await second.GetAsync(id))!.Report.Score.Value);
    }

    [Fact]
    public async Task Upgrade_FromSchemaVersion3_KeepsExistingHistory()
    {
        // База предыдущей версии приложения (миграции 1–3) с уже сохранённой проверкой.
        var factory = new SqliteConnectionFactory(_databasePath);
        var oldMigrations = Migrations.All.Where(m => m.Version <= 3).ToList();
        await new DatabaseMigrator(factory, NullLogger<DatabaseMigrator>.Instance, oldMigrations).InitializeAsync();
        await using (var connection = await factory.OpenAsync())
        {
            await connection.ExecuteAsync(
                "INSERT INTO diagnostic_runs (started_utc, completed_utc, score, results_json) VALUES ('2026-11-01T10:00:00.0000000+00:00', '2026-11-01T10:00:03.0000000+00:00', 88, '[]');");
        }

        var repository = await OpenAsync(); // обновление схемы до текущей версии

        var run = Assert.Single(await repository.ListAsync());
        Assert.Equal(88, run.Report.Score.Value);
        Assert.Null(run.ReportPath);
    }
}

/// <summary>Настоящий PDF во временной памяти: текст извлекается обратно и проверяется.</summary>
public class MigraDocPdfReportWriterTests
{
    private static ReportDocument Document(int rows) => new(
        ApplicationName: "PC Doctor Ultimate",
        Title: "Отчёт о диагностике компьютера",
        Subtitle: "Проверка от 26.11.2026 01:03",
        Score: 84,
        ScoreStatus: "Хорошее состояние",
        ScoreSeverity: Severity.Ok,
        Summary: [new("Дата et heure", "26.11.2026"), new("Продолжительность", "2,5 с")],
        Note: "Données au moment de la vérification : élevée, très, garçon, œuvre, « guillemets ».",
        Sections:
        [
            new("Оперативная память", ["Состояние", "Проверка", "Подробности"],
                [.. Enumerable.Range(1, rows).Select(i => new ReportRow(Severity.Warning, ["Предупреждение", $"Высокое использование памяти {i}", "Используется 26,8 ГБ из 31,6 ГБ (85 %)."]))]),
            new("Ошибки, предупреждения и рекомендации", ["État", "Problème", "Recommandation"],
                [new ReportRow(Severity.Critical, ["Critique", "Disque presque plein", "Libérez de l'espace dès que possible."])]),
        ],
        FooterText: "PC Doctor Ultimate · отчёт создан 26.11.2026 21:40",
        PageLabelFormat: "Страница {0} из {1}",
        CultureName: "ru-RU");

    private static (int Pages, string Text, byte[] Bytes) Render(ReportDocument document)
    {
        using var stream = new MemoryStream();
        new MigraDocPdfReportWriter().Write(document, stream);
        var bytes = stream.ToArray();
        using var pdf = PdfDocument.Open(bytes);
        var text = string.Join("\n", pdf.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
        return (pdf.NumberOfPages, text, bytes);
    }

    [Fact]
    public void Pdf_IsValid_AndContainsCyrillicAndFrenchText()
    {
        var (_, text, bytes) = Render(Document(rows: 3));

        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Contains("Отчёт", text, StringComparison.Ordinal);
        Assert.Contains("диагностике", text, StringComparison.Ordinal);
        Assert.Contains("élevée", text, StringComparison.Ordinal);
        Assert.Contains("garçon", text, StringComparison.Ordinal);
        Assert.Contains("œuvre", text, StringComparison.Ordinal);
        Assert.Contains("Libérez", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_ContainsScore_Tables_AndRecommendations()
    {
        var (_, text, _) = Render(Document(rows: 2));

        Assert.Contains("84", text, StringComparison.Ordinal);
        Assert.Contains("Хорошее", text, StringComparison.Ordinal);
        Assert.Contains("Продолжительность", text, StringComparison.Ordinal);
        Assert.Contains("Подробности", text, StringComparison.Ordinal);
        Assert.Contains("Recommandation", text, StringComparison.Ordinal);
        Assert.Contains("(85", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LongReport_HasNumberedPages_InFooter()
    {
        var (pages, text, _) = Render(Document(rows: 80));

        Assert.True(pages >= 2, $"Expected several pages, got {pages}");
        Assert.Contains($"Страница 1 из {pages}", text, StringComparison.Ordinal);
        Assert.Contains($"Страница {pages} из {pages}", text, StringComparison.Ordinal);
        Assert.Contains("отчёт создан", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Writing_IsRepeatable()
    {
        var first = Render(Document(rows: 5));
        var second = Render(Document(rows: 5));

        Assert.Equal(first.Pages, second.Pages);
        Assert.Equal(first.Text, second.Text);
    }
}
