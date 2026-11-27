using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Reports;
using PcDoctor.App.Services;
using PcDoctor.App.ViewModels;
using PcDoctor.Application.Diagnostics;
using PcDoctor.Application.History;
using PcDoctor.Application.Reports;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Core.Diagnostics.Rules;
using PcDoctor.Core.Reports;
using PcDoctor.Infrastructure.Reports;
using UglyToad.PdfPig;

namespace PcDoctor.App.Tests.History;

internal static class HistoryData
{
    private const long Gb = 1L << 30;
    public static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Проверка с «устаревшими» сохранёнными значениями — 26,8 ГБ памяти и 3 ГБ на диске C:.</summary>
    public static StoredDiagnosticRun Run(long id, DateTimeOffset completed, int score, params CheckResult[] results) =>
        new(id, new DiagnosticReport(completed.AddSeconds(-2.5), completed, new HealthScore(score),
            results.Length > 0 ? results :
            [
                CpuRules.Evaluate(21, "Intel(R) Core(TM) Ultra 7 258V", []),
                MemoryRules.Evaluate((long)(31.6 * Gb), (long)(4.8 * Gb)),
                DiskSpaceRules.Evaluate("C:", 100 * Gb, 3 * Gb, true),
            ]), null);
}

[Collection(LocalizerTestGroup.Name)]
public class ReportContentBuilderTests
{
    [Fact]
    public void Build_UsesStoredValues_InRussian()
    {
        var builder = new ReportContentBuilder(Localizer.Instance, new CheckResultFormatter(Localizer.Instance));
        var run = HistoryData.Run(1, HistoryData.T0, 49);

        var document = builder.Build(run, HistoryData.T0.AddDays(6));

        Assert.Equal("Отчёт о диагностике компьютера", document.Title);
        Assert.Equal(49, document.Score);                  // сохранённая оценка, не пересчитанная
        Assert.Equal(Severity.Critical, document.ScoreSeverity);
        Assert.Equal("Критическое состояние", document.ScoreStatus);
        Assert.Contains(document.Summary, f => f.Label == "Продолжительность:" && f.Value == "2,5 с");
        Assert.Contains(document.Sections, s => s.Title == "Процессор");
        Assert.Contains(document.Sections, s => s.Title == "Оперативная память");
        Assert.Contains(document.Sections, s => s.Title == "Свободное место на дисках");
        var memory = document.Sections.Single(s => s.Title == "Оперативная память").Rows.Single();
        Assert.Contains("26,8 ГБ", memory.Cells[2], StringComparison.Ordinal); // значение на момент проверки
        var issues = document.Sections[^1];
        Assert.Equal("Ошибки, предупреждения и рекомендации", issues.Title);
        Assert.Contains(issues.Rows, r => r.Severity == Severity.Critical && r.Cells[2].Contains("Освободите место", StringComparison.Ordinal));
        Assert.Equal("Страница {0} из {1}", document.PageLabelFormat);
    }

    [Fact]
    public void Build_TranslatesToFrench()
    {
        var localizer = Localizer.Instance;
        try
        {
            localizer.SetLanguage("fr-FR");
            var builder = new ReportContentBuilder(localizer, new CheckResultFormatter(localizer));

            var document = builder.Build(HistoryData.Run(1, HistoryData.T0, 49), HistoryData.T0);

            Assert.Equal("Rapport de diagnostic du PC", document.Title);
            Assert.Equal("Page {0} sur {1}", document.PageLabelFormat);
            Assert.Contains(document.Sections, s => s.Title == "Mémoire");
            Assert.Contains(document.Summary, f => f.Label == "Durée :"); // французская типографика
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Theory]
    [InlineData("ru-RU", "Отчёт о диагностике компьютера", "Страница 1 из")]
    [InlineData("fr-FR", "Rapport de diagnostic du PC", "Page 1 sur")]
    public void EndToEnd_PdfContainsTranslatedText(string language, string title, string pageLabel)
    {
        var localizer = Localizer.Instance;
        try
        {
            localizer.SetLanguage(language);
            var document = new ReportContentBuilder(localizer, new CheckResultFormatter(localizer))
                .Build(HistoryData.Run(1, HistoryData.T0, 49), HistoryData.T0);
            using var stream = new MemoryStream();
            new MigraDocPdfReportWriter().Write(document, stream);

            using var pdf = PdfDocument.Open(stream.ToArray());
            var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));

            foreach (var word in title.Split(' '))
            {
                Assert.Contains(word, text, StringComparison.Ordinal);
            }

            Assert.Contains(pageLabel.Split(' ')[0], text, StringComparison.Ordinal);
            if (language == "fr-FR")
            {
                Assert.Contains("Mémoire", text, StringComparison.Ordinal);
                Assert.Contains("Libérez", text, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("Освободите", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            localizer.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Fact]
    public void Duration_IsFormattedHumanReadable()
    {
        Assert.Equal("2,5 с", ReportContentBuilder.FormatDuration(TimeSpan.FromSeconds(2.5), Localizer.Instance));
        Assert.Equal("1 мин 30 с", ReportContentBuilder.FormatDuration(TimeSpan.FromSeconds(90), Localizer.Instance));
    }
}

[Collection(LocalizerTestGroup.Name)]
public class HistoryViewModelTests
{
    private static (HistoryViewModel Vm, FakeHistory History, FakeExport Export, FakeDialogs Dialogs) Create(params StoredDiagnosticRun[] runs)
    {
        var history = new FakeHistory(runs);
        var export = new FakeExport();
        var dialogs = new FakeDialogs();
        var vm = new HistoryViewModel(history, export, new FakeDiagnostics(), Localizer.Instance,
            new CheckResultFormatter(Localizer.Instance), dialogs, new FakeLauncher(), new ImmediateDispatcher(),
            NullLogger<HistoryViewModel>.Instance);
        return (vm, history, export, dialogs);
    }

    private static StoredDiagnosticRun[] ThreeRuns() =>
    [
        HistoryData.Run(1, HistoryData.T0, 90),
        HistoryData.Run(2, HistoryData.T0.AddDays(2), 45),
        HistoryData.Run(3, HistoryData.T0.AddDays(1), 70),
    ];

    private static long[] VisibleIds(HistoryViewModel vm) => [.. vm.View.Cast<HistoryItemViewModel>().Select(i => i.Id)];

    [Fact]
    public void Sorting_ByDateAndScore()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();

            Assert.Equal([2, 3, 1], VisibleIds(vm)); // сначала новые
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == HistorySort.Oldest);
            Assert.Equal([1, 3, 2], VisibleIds(vm));
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == HistorySort.Worst);
            Assert.Equal([2, 3, 1], VisibleIds(vm));
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == HistorySort.Best);
            Assert.Equal([1, 3, 2], VisibleIds(vm));
        });
    }

    [Fact]
    public void DeleteResult_SurvivesTheAutomaticReload_ManualRefreshClearsIt()
    {
        UiThread.Run(async () =>
        {
            var (vm, history, export, _) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            vm.RequestDeleteCommand.Execute(vm.Items.Single(i => i.Id == 2));
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            // После удаления список перечитан автоматически, сообщение о результате осталось.
            Assert.Equal(2, history.Lists);
            Assert.True(vm.HasMessage);

            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.False(vm.HasMessage);
            Assert.Equal(3, history.Lists);
            Assert.Equal([2L], history.Deleted); // кнопка ничего не удаляет
            Assert.Empty(export.Calls);          // и не создаёт отчёты
            Assert.Equal([3L, 1L], VisibleIds(vm));
        });
    }

    [Fact]
    public void PdfResult_SurvivesTheAutomaticReload()
    {
        UiThread.Run(async () =>
        {
            var (vm, history, _, dialogs) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            vm.OpenCommand.Execute(vm.Items.Single(i => i.Id == 1));
            dialogs.Choice = new SaveFileChoice(@"C:\Temp\r.pdf", false);

            await vm.CreatePdfCommand.ExecuteAsync(null);

            Assert.Equal(2, history.Lists);
            Assert.True(vm.HasMessage);
            Assert.True(vm.MessageIsSuccess);
        });
    }

    [Fact]
    public void Filtering_ByResult_AndSearch()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();

            vm.SelectedFilter = vm.Filters.Single(f => f.Value == HistoryFilter.Critical);
            Assert.Equal([2], VisibleIds(vm));
            vm.SelectedFilter = vm.Filters.Single(f => f.Value == HistoryFilter.Good);
            Assert.Equal([1], VisibleIds(vm));

            vm.SelectedFilter = vm.Filters[0];
            vm.SearchText = "Диск почти заполнен"; // название проблемы, сохранённой в проверке
            Assert.Equal(3, VisibleIds(vm).Length);
            vm.SearchText = "нет такого";
            Assert.Empty(VisibleIds(vm));
            Assert.True(vm.HasEmptyText);
        });
    }

    [Fact]
    public void LargeHistory_FiltersQuickly_AndRefreshDoesNotDuplicate()
    {
        UiThread.Run(async () =>
        {
            var runs = Enumerable.Range(1, 1000)
                .Select(i => HistoryData.Run(i, HistoryData.T0.AddMinutes(i), 30 + (i % 70)))
                .ToArray();
            var (vm, _, _, _) = Create(runs);

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await vm.OnNavigatedToAsync();
            vm.SelectedFilter = vm.Filters.Single(f => f.Value == HistoryFilter.Critical);
            vm.SearchText = "Диск";
            vm.SelectedFilter = vm.Filters[0];
            vm.SearchText = string.Empty;
            stopwatch.Stop();

            Assert.Equal(1000, vm.Items.Count);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"1000 runs took {stopwatch.Elapsed}");

            await vm.OnNavigatedToAsync();
            await vm.OnNavigatedToAsync();
            Assert.Equal(1000, vm.Items.Count);
            Assert.Equal(1000, VisibleIds(vm).Distinct().Count());
        });
    }

    [Fact]
    public void EmptyHistory_ShowsEmptyText()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create();
            await vm.OnNavigatedToAsync();

            Assert.Empty(vm.Items);
            Assert.True(vm.HasEmptyText);
        });
    }

    [Fact]
    public void Open_ShowsStoredResults()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            var item = vm.Items.Single(i => i.Id == 2);

            vm.OpenCommand.Execute(item);

            Assert.True(vm.IsDetailOpen);
            Assert.Equal("45", vm.Selected!.ScoreText);
            Assert.Contains(vm.DetailGroups.SelectMany(g => g.Items), i => i.Detail.Contains("26,8 ГБ", StringComparison.Ordinal));
            vm.BackCommand.Execute(null);
            Assert.True(vm.IsListVisible);
        });
    }

    [Fact]
    public void Delete_RequiresConfirmation_AndCancelKeepsEntry()
    {
        UiThread.Run(async () =>
        {
            var (vm, history, _, _) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            var item = vm.Items.Single(i => i.Id == 3);

            vm.RequestDeleteCommand.Execute(item);
            Assert.True(vm.IsConfirmingDelete);
            Assert.Empty(history.Deleted);

            vm.CancelDeleteCommand.Execute(null);
            Assert.False(vm.IsConfirmingDelete);
            Assert.Empty(history.Deleted);

            vm.RequestDeleteCommand.Execute(item);
            await vm.ConfirmDeleteCommand.ExecuteAsync(null);

            Assert.Equal([3L], history.Deleted);
            Assert.Equal([2, 1], VisibleIds(vm));
        });
    }

    [Fact]
    public void CreatePdf_PassesOverwriteConfirmation_FromDialog()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, export, dialogs) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            vm.OpenCommand.Execute(vm.Items.Single(i => i.Id == 1));

            dialogs.Choice = null; // пользователь отменил выбор файла
            await vm.CreatePdfCommand.ExecuteAsync(null);
            Assert.Empty(export.Calls);

            dialogs.Choice = new SaveFileChoice(@"C:\Reports\r.pdf", OverwriteConfirmed: true);
            await vm.CreatePdfCommand.ExecuteAsync(null);
            Assert.Equal((1L, @"C:\Reports\r.pdf", true), export.Calls.Single());
            Assert.True(vm.MessageIsSuccess);
        });
    }

    [Fact]
    public void CreatePdf_Failure_ShowsMessage_AndKeepsHistory()
    {
        UiThread.Run(async () =>
        {
            var (vm, history, export, dialogs) = Create(ThreeRuns());
            await vm.OnNavigatedToAsync();
            vm.OpenCommand.Execute(vm.Items.Single(i => i.Id == 1));
            dialogs.Choice = new SaveFileChoice(@"C:\Reports\r.pdf", OverwriteConfirmed: false);
            export.Result = new ReportExportResult(ReportExportStatus.Failed);

            await vm.CreatePdfCommand.ExecuteAsync(null);

            Assert.False(vm.MessageIsSuccess);
            Assert.Contains("История не изменена", vm.MessageText, StringComparison.Ordinal);
            Assert.Equal(3, vm.Items.Count);
            Assert.Empty(history.Deleted);
        });
    }

    private sealed class FakeHistory(StoredDiagnosticRun[] runs) : IHistoryService
    {
        private readonly List<StoredDiagnosticRun> _runs = [.. runs];

        public List<long> Deleted { get; } = [];

        public int Lists { get; private set; }

        public Task<IReadOnlyList<StoredDiagnosticRun>> ListAsync(CancellationToken cancellationToken = default)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<StoredDiagnosticRun>>([.. _runs]);
        }

        public Task<StoredDiagnosticRun?> GetAsync(long id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_runs.FirstOrDefault(r => r.Id == id));

        public Task<bool> DeleteAsync(long id, bool confirmedByUser, CancellationToken cancellationToken = default)
        {
            Assert.True(confirmedByUser);
            Deleted.Add(id);
            return Task.FromResult(_runs.RemoveAll(r => r.Id == id) > 0);
        }
    }

    private sealed class FakeExport : IReportExportService
    {
        public List<(long Id, string Path, bool Overwrite)> Calls { get; } = [];

        public ReportExportResult? Result { get; set; }

        public Task<ReportExportResult> ExportAsync(long runId, string targetPath, bool overwriteConfirmed, CancellationToken cancellationToken = default)
        {
            Calls.Add((runId, targetPath, overwriteConfirmed));
            return Task.FromResult(Result ?? new ReportExportResult(ReportExportStatus.Success, targetPath));
        }
    }

    private sealed class FakeDialogs : IFileDialogService
    {
        public SaveFileChoice? Choice { get; set; }

        public SaveFileChoice? AskSavePdf(string suggestedFileName) => Choice;

        // История проверок не экспортирует журнал действий.
        public SaveFileChoice? AskSaveCsv(string suggestedFileName) =>
            throw new InvalidOperationException("History must not ask for a CSV file.");
    }

    private sealed class FakeLauncher : IFileLauncher
    {
        public bool Open(string path) => false;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class FakeDiagnostics : IDiagnosticsService
    {
        public bool IsRunning => false;

        public DiagnosticReport? LatestReport => null;

        public event EventHandler? RunStarted { add { } remove { } }

        public event EventHandler<DiagnosticProgress>? ProgressChanged { add { } remove { } }

        public event EventHandler<DiagnosticReport?>? RunCompleted { add { } remove { } }

        public event EventHandler<DiagnosticReport?>? LatestReportChanged { add { } remove { } }

        public Task<DiagnosticReport?> LoadLatestAsync(CancellationToken cancellationToken = default) => Task.FromResult<DiagnosticReport?>(null);

        public Task<DiagnosticReport?> ReloadLatestAsync(CancellationToken cancellationToken = default) => Task.FromResult<DiagnosticReport?>(null);

        public Task<DiagnosticReport> RunAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
