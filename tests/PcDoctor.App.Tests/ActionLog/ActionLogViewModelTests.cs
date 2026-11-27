using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PcDoctor.App.ActionLog;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.App.ViewModels;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.ActionLog;

namespace PcDoctor.App.Tests.ActionLog;

/// <summary>Сервис журнала под управлением теста: фильтры как в базе, запоминает вызовы.</summary>
internal sealed class FakeActionLogService : IActionLogService
{
    public List<ActionLogRecord> Records { get; } = [];

    public List<ActionLogQuery> Queries { get; } = [];

    /// <summary>Если задано — столько записей «подходит» под фильтр (имитация предела загрузки).</summary>
    public int? TotalOverride { get; set; }

    public bool FailQuery { get; set; }

    public List<bool> ClearCalls { get; } = [];

    public ActionLogClearResult ClearResult { get; set; } = new(ActionLogClearStatus.Success, 0);

    public List<(IReadOnlyList<ActionLogRecord> Records, string Path, bool Overwrite, IActionLogCsvFormat Format)> Exports { get; } = [];

    public ActionLogExportStatus ExportStatus { get; set; } = ActionLogExportStatus.Success;

    public Task<ActionLogPage> QueryAsync(ActionLogQuery query, CancellationToken cancellationToken = default)
    {
        Queries.Add(query);
        if (FailQuery)
        {
            throw new InvalidOperationException("database is locked");
        }

        var rows = Records
            .Where(r => query.Category is null || r.Category == query.Category)
            .Where(r => query.Outcome is null || r.Outcome == query.Outcome)
            .Where(r => query.FromUtc is null || r.TimestampUtc >= query.FromUtc)
            .OrderByDescending(r => r.TimestampUtc)
            .ToList();
        return Task.FromResult(new ActionLogPage([.. rows.Take(query.Limit)], TotalOverride ?? rows.Count));
    }

    public Task<ActionLogClearResult> ClearAsync(bool confirmedByUser, CancellationToken cancellationToken = default)
    {
        ClearCalls.Add(confirmedByUser);
        return Task.FromResult(ClearResult);
    }

    public Task<ActionLogExportResult> ExportCsvAsync(
        ActionLogQuery query, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("The page exports exactly the records it shows.");

    public Task<ActionLogExportResult> ExportCsvAsync(
        IReadOnlyList<ActionLogRecord> records, string targetPath, bool overwriteConfirmed, IActionLogCsvFormat format, CancellationToken cancellationToken = default)
    {
        Exports.Add((records, targetPath, overwriteConfirmed, format));
        return Task.FromResult(ExportStatus == ActionLogExportStatus.Success
            ? new ActionLogExportResult(ActionLogExportStatus.Success, targetPath, records.Count, records.Count)
            : new ActionLogExportResult(ExportStatus, targetPath));
    }
}

internal sealed class FakeCsvDialogs : IFileDialogService
{
    public SaveFileChoice? Choice { get; set; }

    public List<string> Suggested { get; } = [];

    public SaveFileChoice? AskSavePdf(string suggestedFileName) =>
        throw new InvalidOperationException("The activity log must not ask for a PDF file.");

    public SaveFileChoice? AskSaveCsv(string suggestedFileName)
    {
        Suggested.Add(suggestedFileName);
        return Choice;
    }
}

internal static class ActionLogData
{
    public static readonly DateTimeOffset Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    public static ActionLogRecord Cleanup(long id, DateTimeOffset at, string outcome = "Completed") =>
        new(id, at, "Cleanup", "MoveToRecycleBin", "UserTemp", outcome, """{"removed":312,"bytes":61087727,"skipped":{"InUse":2}}""");

    public static ActionLogRecord Startup(long id, DateTimeOffset at, string outcome = "Completed") =>
        new(id, at, "Startup", "Disable", "RunUser|OneDrive", outcome,
            """{"source":"RunUser","Name":"OneDrive","command":"\"C:\\Program Files\\OneDrive\\OneDrive.exe\" /background"}""");

    public static ActionLogRecord Report(long id, DateTimeOffset at, string outcome = "Failed") =>
        new(id, at, "Report", "ExportPdf", "15", outcome, outcome == "Failed" ? """{"reason":"FileInUse"}""" : null);

    /// <summary>Пять записей за месяц: новые — сверху.</summary>
    public static IEnumerable<ActionLogRecord> Sample() =>
    [
        Cleanup(1, Now.AddDays(-20)),
        Startup(2, Now.AddDays(-5), "Failed"),
        Report(3, Now.AddDays(-2)),
        new(4, Now.AddHours(-3), "History", "DeleteRun", "12", "Completed", null),
        Cleanup(5, Now.AddHours(-1), "Cancelled"),
    ];
}

[Collection(LocalizerTestGroup.Name)]
public class ActionLogViewModelTests
{
    private static readonly string[] Secrets = ["hunter2", "abc123", "k-999", "p4ss"];

    private static (ActionLogViewModel Vm, FakeActionLogService Service, FakeCsvDialogs Dialogs, FakeTimeProvider Time) Create(
        IEnumerable<ActionLogRecord>? records = null)
    {
        var service = new FakeActionLogService();
        service.Records.AddRange(records ?? ActionLogData.Sample());
        var dialogs = new FakeCsvDialogs();
        var time = new FakeTimeProvider(ActionLogData.Now);
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time"));
        var vm = new ActionLogViewModel(service, Localizer.Instance, new ActionLogTextFormatter(Localizer.Instance), dialogs, time,
            NullLogger<ActionLogViewModel>.Instance);
        return (vm, service, dialogs, time);
    }

    private static long[] VisibleIds(ActionLogViewModel vm) => [.. vm.View.Cast<ActionLogItemViewModel>().Select(i => i.Id)];

    private static void WithLanguage(string language, Action action)
    {
        try
        {
            Localizer.Instance.SetLanguage(language);
            action();
        }
        finally
        {
            Localizer.Instance.SetLanguage(Localizer.DefaultLanguage);
        }
    }

    [Fact]
    public void OpeningThePage_LoadsNewestFirst_WithReadableRussianTexts()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();

            await vm.OnNavigatedToAsync();

            Assert.Equal([5, 4, 3, 2, 1], VisibleIds(vm));
            Assert.Equal("Записей: 5", vm.CountText);
            Assert.False(vm.HasEmptyText);
            Assert.False(vm.HasTruncation);
            var cleanup = vm.Items.Single(i => i.Id == 1);
            Assert.Equal("Очистка", cleanup.CategoryText);
            Assert.Equal("Перемещение в Корзину", cleanup.ActionText);
            Assert.Equal(Localizer.Instance["CleanupCategory_UserTemp"], cleanup.TargetText);
            Assert.Equal("Успешно", cleanup.OutcomeText);
            Assert.Equal("Удалено файлов: 312; Освобождено: 58,3 МБ; Пропущено файлов: 2", cleanup.DetailsText);
            var startup = vm.Items.Single(i => i.Id == 2);
            Assert.Equal("OneDrive (" + Localizer.Instance["StartupSource_RunUser"] + ")", startup.TargetText);
            Assert.Equal("Ошибка", startup.OutcomeText);
            Assert.Equal("Проверка № 15", vm.Items.Single(i => i.Id == 3).TargetText);
            Assert.Equal("Причина: Файл занят другой программой", vm.Items.Single(i => i.Id == 3).DetailsText);

            // Загрузка — все записи по фильтрам, новые сначала, в пределах одной загрузки.
            var query = service.Queries.Single();
            Assert.Equal((null, null, null, true, ActionLogQuery.MaxLimit), (query.Category, query.Outcome, query.FromUtc, query.NewestFirst, query.Limit));
        });
    }

    [Fact]
    public void EmptyJournal_ShowsExplanation_AndDisablesExport()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create([]);

            await vm.OnNavigatedToAsync();

            Assert.Equal(Localizer.Instance["ActionLog_Empty"], vm.EmptyText);
            Assert.False(vm.ExportCommand.CanExecute(null));
        });
    }

    [Fact]
    public void Filters_GoToTheDatabaseQuery()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();

            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "Cleanup");
            Assert.Equal("Cleanup", service.Queries[^1].Category);
            Assert.Equal([5, 1], VisibleIds(vm));

            vm.SelectedOutcome = vm.Outcomes.Single(o => o.Value == "Cancelled");
            Assert.Equal(("Cleanup", "Cancelled"), (service.Queries[^1].Category, service.Queries[^1].Outcome));
            Assert.Equal([5], VisibleIds(vm));

            vm.SelectedCategory = vm.Categories[0];
            vm.SelectedOutcome = vm.Outcomes[0];
            vm.SelectedPeriod = vm.Periods.Single(p => p.Value == ActionLogPeriod.Last7Days);
            Assert.Equal(ActionLogData.Now.AddDays(-7), service.Queries[^1].FromUtc);
            Assert.Equal([5, 4, 3, 2], VisibleIds(vm));

            // «Сегодня» — с полуночи по местному времени (UTC+3): 20.11 00:00 MSK = 19.11 21:00 UTC.
            vm.SelectedPeriod = vm.Periods.Single(p => p.Value == ActionLogPeriod.Today);
            Assert.Equal(new DateTimeOffset(2026, 11, 19, 21, 0, 0, TimeSpan.Zero), service.Queries[^1].FromUtc);
            Assert.Equal([5, 4], VisibleIds(vm));

            vm.SelectedPeriod = vm.Periods.Single(p => p.Value == ActionLogPeriod.Last30Days);
            Assert.Equal(ActionLogData.Now.AddDays(-30), service.Queries[^1].FromUtc);

            vm.SearchText = "OneDrive";
            vm.ResetFiltersCommand.Execute(null);
            var reset = service.Queries[^1];
            Assert.Equal((null, null, null), (reset.Category, reset.Outcome, reset.FromUtc));
            Assert.Equal(string.Empty, vm.SearchText);
            Assert.Equal(5, VisibleIds(vm).Length);
        });
    }

    [Fact]
    public void FilteredEmptyResult_SaysNoMatches_NotEmptyJournal()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create();
            await vm.OnNavigatedToAsync();

            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "ActionLog");

            Assert.Empty(VisibleIds(vm));
            Assert.Equal(Localizer.Instance["ActionLog_NoMatches"], vm.EmptyText);
        });
    }

    [Fact]
    public void Search_UsesTextsInTheInterfaceLanguage()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();
            var queries = service.Queries.Count;

            vm.SearchText = "корзину";
            Assert.Equal([5, 1], VisibleIds(vm));
            Assert.Equal("Показано 2 из 5", vm.CountText);

            vm.SearchText = "ОШИБКА";            // результат, без учёта регистра
            Assert.Equal([3, 2], VisibleIds(vm));

            vm.SearchText = "занят другой";       // причина из подробностей
            Assert.Equal([3], VisibleIds(vm));

            vm.SearchText = "нет такого";
            Assert.Empty(VisibleIds(vm));
            Assert.Equal(Localizer.Instance["ActionLog_NoMatches"], vm.EmptyText);
            Assert.False(vm.ExportCommand.CanExecute(null));

            Assert.Equal(queries, service.Queries.Count); // поиск не обращается к базе
        });
    }

    [Fact]
    public void Sorting_ByTimeCategoryAndOutcome()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create();
            await vm.OnNavigatedToAsync();

            vm.SelectedSort = vm.Sorts.Single(s => s.Value == ActionLogSort.Oldest);
            Assert.Equal([1, 2, 3, 4, 5], VisibleIds(vm));

            // «Автозагрузка», «История проверок», «Отчёты», «Очистка» (новые — первыми внутри категории)
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == ActionLogSort.Category);
            Assert.Equal([2, 4, 3, 5, 1], VisibleIds(vm));

            // Ошибки, затем отменённые, затем успешные.
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == ActionLogSort.Outcome);
            Assert.Equal([3, 2, 5, 4, 1], VisibleIds(vm));

            vm.SelectedSort = vm.Sorts.Single(s => s.Value == ActionLogSort.Newest);
            Assert.Equal([5, 4, 3, 2, 1], VisibleIds(vm));
        });
    }

    [Fact]
    public void SelectingARecord_ShowsDetails_WithSecretsMasked()
    {
        UiThread.Run(async () =>
        {
            ActionLogRecord leaky = new(9, ActionLogData.Now, "Startup", "Enable", "RunUser|Sync --password=hunter2", "Completed",
                """{"source":"RunUser","Name":"Sync","command":"sync.exe --token abc123 --api-key=k-999","password":"p4ss"}""");
            var (vm, _, _, _) = Create([leaky]);
            await vm.OnNavigatedToAsync();

            vm.Selected = vm.Items.Single();

            Assert.True(vm.HasSelection);
            var item = vm.Selected;
            var shown = string.Join("|", item.TargetText, item.DetailsText, string.Join("|", item.DetailFields.Select(f => f.Label + f.Value)));
            foreach (var secret in Secrets)
            {
                Assert.DoesNotContain(secret, shown, StringComparison.Ordinal);
            }

            Assert.Contains(item.DetailFields, f => f.Label == "Команда" && f.Value.Contains("***", StringComparison.Ordinal));

            vm.CloseDetailCommand.Execute(null);
            Assert.False(vm.HasSelection);
        });
    }

    [Fact]
    public void Selection_IsKeptAfterRefresh_AndDroppedWhenHiddenBySearch()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create();
            await vm.OnNavigatedToAsync();
            vm.Selected = vm.Items.Single(i => i.Id == 2);

            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Equal(2, vm.Selected?.Id);

            vm.SearchText = "корзину";
            Assert.Null(vm.Selected);
        });
    }

    [Fact]
    public void Export_SavesExactlyWhatIsShown_InShownOrder_WithLocalizedFormat()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, dialogs, _) = Create();
            await vm.OnNavigatedToAsync();
            vm.SearchText = "корзину";
            vm.SelectedSort = vm.Sorts.Single(s => s.Value == ActionLogSort.Oldest);
            dialogs.Choice = new SaveFileChoice(@"C:\Temp\log.csv", OverwriteConfirmed: true);
            var queriesBefore = service.Queries.Count;

            await vm.ExportCommand.ExecuteAsync(null);

            var export = service.Exports.Single();
            Assert.Equal([1L, 5L], export.Records.Select(r => r.Id));
            Assert.Equal((@"C:\Temp\log.csv", true), (export.Path, export.Overwrite));
            Assert.Equal("ru-RU", export.Format.Culture.Name);
            Assert.Equal(["№", "Дата и время", "Категория", "Действие", "Объект", "Результат", "Подробности"], export.Format.Headers);
            Assert.Matches(@"^PC-Doctor-ActionLog-\d{4}-\d{2}-\d{2}_\d{4}\.csv$", dialogs.Suggested.Single());
            Assert.True(vm.MessageIsSuccess);
            Assert.Equal("Сохранено записей: 2. Файл: C:\\Temp\\log.csv", vm.MessageText);
            Assert.Equal(queriesBefore + 1, service.Queries.Count); // журнал перечитан: видна запись об экспорте
        });
    }

    [Fact]
    public void Export_CancelledDialog_DoesNothing()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, dialogs, _) = Create();
            await vm.OnNavigatedToAsync();
            dialogs.Choice = null;

            await vm.ExportCommand.ExecuteAsync(null);

            Assert.Empty(service.Exports);
            Assert.False(vm.HasMessage);
        });
    }

    [Theory]
    [InlineData(ActionLogExportStatus.FileInUse)]
    [InlineData(ActionLogExportStatus.AccessDenied)]
    [InlineData(ActionLogExportStatus.InvalidPath)]
    [InlineData(ActionLogExportStatus.Failed)]
    [InlineData(ActionLogExportStatus.Cancelled)]
    public void Export_Failure_ShowsLocalizedReason(ActionLogExportStatus status)
    {
        UiThread.Run(async () =>
        {
            var (vm, service, dialogs, _) = Create();
            await vm.OnNavigatedToAsync();
            dialogs.Choice = new SaveFileChoice(@"C:\Temp\log.csv", false);
            service.ExportStatus = status;

            await vm.ExportCommand.ExecuteAsync(null);

            Assert.False(vm.MessageIsSuccess);
            Assert.Equal(Localizer.Instance[$"ActionLogExportStatus_{status}"], vm.MessageText);
        });
    }

    [Fact]
    public void TruncatedLoad_ShowsBanner_AndExportWarnsAboutTheLimit()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, dialogs, _) = Create();
            service.TotalOverride = 12_345;
            await vm.OnNavigatedToAsync();

            Assert.True(vm.IsTruncated);
            Assert.True(vm.HasTruncation);
            Assert.Contains("12 345", vm.TruncationText.Replace('\u00A0', ' '), StringComparison.Ordinal);
            Assert.Contains("10 000", vm.TruncationText.Replace('\u00A0', ' '), StringComparison.Ordinal);

            dialogs.Choice = new SaveFileChoice(@"C:\Temp\log.csv", false);
            await vm.ExportCommand.ExecuteAsync(null);

            // Файл сохранён, но сообщение — предупреждение, а не «успех».
            Assert.False(vm.MessageIsSuccess);
            var message = vm.MessageText.Replace('\u00A0', ' ');
            Assert.StartsWith("Сохранено записей: 5.", message, StringComparison.Ordinal);
            Assert.Contains("экспорт ограничен 10 000 записями, а под фильтры подходит 12 345", message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Clear_AsksFirst_DefaultsToCancel_AndShowsResult()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();
            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "Report"); // фильтр не ограничивает очистку
            service.ClearResult = new ActionLogClearResult(ActionLogClearStatus.Success, 5);

            await vm.RequestClearCommand.ExecuteAsync(null);
            Assert.True(vm.IsConfirmingClear);
            Assert.Contains("— 5, независимо от фильтров", vm.ClearText, StringComparison.Ordinal);
            Assert.Empty(service.ClearCalls);

            vm.CancelClearCommand.Execute(null);
            Assert.False(vm.IsConfirmingClear);
            Assert.Empty(service.ClearCalls);

            await vm.RequestClearCommand.ExecuteAsync(null);
            await vm.ConfirmClearCommand.ExecuteAsync(null);

            Assert.Equal([true], service.ClearCalls);
            Assert.False(vm.IsConfirmingClear);
            Assert.True(vm.MessageIsSuccess);
            Assert.Equal("Журнал очищен. Удалено записей: 5. Добавлена запись об очистке.", vm.MessageText);
        });
    }

    [Fact]
    public void Confirm_WithoutRequest_DoesNotClear()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();

            await vm.ConfirmClearCommand.ExecuteAsync(null);

            Assert.Empty(service.ClearCalls);
        });
    }

    [Fact]
    public void Clear_OnEmptyJournal_SaysSo_WithoutAsking()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create([]);
            await vm.OnNavigatedToAsync();

            await vm.RequestClearCommand.ExecuteAsync(null);

            Assert.False(vm.IsConfirmingClear);
            Assert.Equal(Localizer.Instance["ActionLog_Clear_AlreadyEmpty"], vm.MessageText);
            Assert.Empty(service.ClearCalls);
        });
    }

    [Fact]
    public void Clear_Failure_IsReported()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();
            service.ClearResult = new ActionLogClearResult(ActionLogClearStatus.Failed);

            await vm.RequestClearCommand.ExecuteAsync(null);
            await vm.ConfirmClearCommand.ExecuteAsync(null);

            Assert.False(vm.MessageIsSuccess);
            Assert.Equal(Localizer.Instance["ActionLog_Clear_Failed"], vm.MessageText);
        });
    }

    [Fact]
    public void LoadFailure_IsReported()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            service.FailQuery = true;

            await vm.OnNavigatedToAsync();

            Assert.False(vm.MessageIsSuccess);
            Assert.Equal(Localizer.Instance["ActionLog_LoadFailed"], vm.MessageText);
            Assert.False(vm.IsBusy);
        });
    }

    [Fact]
    public void AfterFailedLoad_ChangingAFilter_TriesAgain()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            service.FailQuery = true;
            await vm.OnNavigatedToAsync();
            service.FailQuery = false;

            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "Cleanup");

            Assert.Equal([5, 1], VisibleIds(vm));
            Assert.False(vm.HasMessage);
        });
    }

    [Fact]
    public void FiltersChangedBeforeOpening_DoNotQueryTheDatabase()
    {
        UiThread.Run(() =>
        {
            var (vm, service, _, _) = Create();

            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "Cleanup");

            Assert.Empty(service.Queries);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void ReopeningThePage_ShowsNewRecords()
    {
        UiThread.Run(async () =>
        {
            var (vm, service, _, _) = Create();
            await vm.OnNavigatedToAsync();
            service.Records.Add(ActionLogData.Report(6, ActionLogData.Now, "Completed"));

            await vm.OnNavigatedToAsync();

            Assert.Equal(6, VisibleIds(vm)[0]);
            Assert.Equal("Записей: 6", vm.CountText);
        });
    }

    [Fact]
    public void LanguageSwitch_TranslatesOptionsAndRecords_KeepingFilters()
    {
        UiThread.Run(async () =>
        {
            var (vm, _, _, _) = Create();
            await vm.OnNavigatedToAsync();
            vm.SelectedCategory = vm.Categories.Single(c => c.Value == "Cleanup");
            vm.Selected = vm.Items.Single(i => i.Id == 1);

            WithLanguage("fr-FR", () =>
            {
                Assert.Equal("Nettoyage", vm.SelectedCategory.Title);
                Assert.Equal("Toutes les catégories", vm.Categories[0].Title);
                Assert.Equal("Plus récentes d'abord", vm.SelectedSort.Title);
                var item = vm.Items.Single(i => i.Id == 1);
                Assert.Equal("Déplacement vers la Corbeille", item.ActionText);
                Assert.Equal("Réussi", item.OutcomeText);
                Assert.StartsWith("Fichiers supprimés : 312", item.DetailsText, StringComparison.Ordinal);
                Assert.Equal(1, vm.Selected?.Id);
                Assert.Equal("Entrées : 2", vm.CountText);
            });

            WithLanguage("en-US", () =>
            {
                vm.SearchText = "recycle";
                Assert.Equal([5, 1], VisibleIds(vm));
                Assert.Equal("Moved to Recycle Bin", vm.Items[0].ActionText);
                Assert.Equal("Activity log", Localizer.Instance["Nav_ActionLog"]);
            });
        });
    }
}

[Collection(LocalizerTestGroup.Name)]
public class ActionLogFormattingTests
{
    private static readonly ActionLogTextFormatter Formatter = new(Localizer.Instance);

    [Fact]
    public void UnknownCodes_AndLegacyRows_AreShownAsIs()
    {
        var record = new ActionLogRecord(7, null, "Future", "DoSomething", null, "Partial", "plain text --token abc");

        Assert.Equal("Future", Formatter.Category(record.Category));
        Assert.Equal("DoSomething", Formatter.Action(record.Category, record.Action));
        Assert.Equal("Partial", Formatter.Outcome(record.Outcome));
        Assert.Equal("Время неизвестно", Formatter.Time(record.TimestampUtc));
        Assert.Equal("—", Formatter.Target(record));
        var field = Assert.Single(Formatter.Details(record));
        Assert.Equal(("Данные", "plain text --token ***"), (field.Label, field.Value));
    }

    [Fact]
    public void UnknownJsonFields_AreListed_AndKnownReasonsTranslated()
    {
        var record = new ActionLogRecord(8, ActionLogData.Now, "ActionLog", "ExportCsv", null, "Failed", """{"reason":"AccessDenied","extra":5}""");

        Assert.Equal("Причина: Нет доступа; extra: 5", Formatter.DetailsSummary(record));
        Assert.Equal("Экспорт журнала в CSV", Formatter.Action(record.Category, record.Action));
    }

    [Fact]
    public void AllKnownCodes_HaveTranslations_InEveryLanguage()
    {
        foreach (var language in Localizer.SupportedLanguages.Select(l => l.Code))
        {
            try
            {
                Localizer.Instance.SetLanguage(language);
                foreach (var category in ActionLogTextFormatter.KnownCategories)
                {
                    Assert.DoesNotContain("[", Formatter.Category(category), StringComparison.Ordinal);
                    foreach (var action in ActionLogTextFormatter.KnownActions[category])
                    {
                        Assert.DoesNotContain("[", Formatter.Action(category, action), StringComparison.Ordinal);
                    }
                }

                foreach (var outcome in ActionLogTextFormatter.KnownOutcomes)
                {
                    Assert.DoesNotContain("[", Formatter.Outcome(outcome), StringComparison.Ordinal);
                }
            }
            finally
            {
                Localizer.Instance.SetLanguage(Localizer.DefaultLanguage);
            }
        }
    }

    [Theory]
    [InlineData("ru-RU", ';', "Дата и время")]
    [InlineData("fr-FR", ';', "Date et heure")]
    [InlineData("en-US", ',', "Date and time")]
    public async Task LocalizedCsv_UsesLanguageSeparator_AndProtectsFormulas(string language, char separator, string timeHeader)
    {
        var record = new ActionLogRecord(1, ActionLogData.Now, "Startup", "Disable", "RunUser|=cmd|' /C calc'!A0", "Completed",
            """{"source":"RunUser","Name":"=cmd|' /C calc'!A0","command":"@SUM(1) Пуск"}""");
        try
        {
            Localizer.Instance.SetLanguage(language);
            var format = new LocalizedActionLogCsvFormat(Localizer.Instance, new ActionLogTextFormatter(Localizer.Instance));
            using var stream = new MemoryStream();

            await ActionLogCsvWriter.WriteAsync(stream, format, [record]);

            var bytes = stream.ToArray();
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
            var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith($"\"{(language == "en-US" ? "No." : language == "fr-FR" ? "N°" : "№")}\"{separator}\"{timeHeader}\"", lines[0], StringComparison.Ordinal);
            Assert.Equal(2, lines.Length);
            // Объект начинается с «=» — в файле он получает префикс «'» и не станет формулой.
            Assert.Contains($"{separator}\"'=cmd|' /C calc'!A0 (", lines[1], StringComparison.Ordinal);
            Assert.Contains("Пуск", lines[1], StringComparison.Ordinal);
        }
        finally
        {
            Localizer.Instance.SetLanguage(Localizer.DefaultLanguage);
        }
    }
}
