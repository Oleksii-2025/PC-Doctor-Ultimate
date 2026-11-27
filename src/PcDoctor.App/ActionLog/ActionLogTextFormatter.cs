using System.Globalization;
using System.Text.Json;
using PcDoctor.App.Localization;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Security;
using PcDoctor.Core.Startup;

namespace PcDoctor.App.ActionLog;

/// <summary>Подпись и значение одной строки подробностей записи.</summary>
public sealed record ActionLogField(string Label, string Value);

/// <summary>
/// Человекочитаемый вид записи журнала действий на языке интерфейса: для страницы и для CSV.
/// Неизвестные (будущие или старые) коды показываются как есть; все строки повторно
/// проходят маскировку секретов.
/// </summary>
public sealed class ActionLogTextFormatter(Localizer localizer)
{
    public static IReadOnlyList<string> KnownCategories { get; } =
    [
        ActionLogCategories.Cleanup,
        ActionLogCategories.Startup,
        ActionLogCategories.History,
        ActionLogCategories.Report,
        ActionLogCategories.ActionLog,
    ];

    public static IReadOnlyList<string> KnownOutcomes { get; } =
    [
        ActionLogOutcomes.Completed,
        ActionLogOutcomes.Failed,
        ActionLogOutcomes.Cancelled,
    ];

    /// <summary>Действия, которые пишут сервисы приложения: категория → действия.</summary>
    public static IReadOnlyDictionary<string, string[]> KnownActions { get; } = new Dictionary<string, string[]>
    {
        [ActionLogCategories.Cleanup] = ["MoveToRecycleBin", "DeletePermanently"],
        [ActionLogCategories.Startup] = ["Enable", "Disable"],
        [ActionLogCategories.History] = ["DeleteRun"],
        [ActionLogCategories.Report] = ["ExportPdf"],
        [ActionLogCategories.ActionLog] = ["Clear", "ExportCsv"],
    };

    public static IReadOnlyList<string> KnownReasons { get; } =
        ["InvalidPath", "NotFound", "AccessDenied", "FileInUse", "Failed", "Error"];

    public CultureInfo Culture => localizer.Culture;

    public string Time(DateTimeOffset? timestampUtc) =>
        timestampUtc is { } value
            ? value.ToLocalTime().ToString("G", localizer.Culture)
            : localizer["ActionLog_UnknownTime"];

    public string Category(string code) =>
        KnownCategories.Contains(code) ? localizer[$"ActionLogCategory_{code}"] : Safe(code);

    public string Action(string category, string action) =>
        KnownActions.TryGetValue(category, out var actions) && actions.Contains(action)
            ? localizer[$"ActionLogAction_{category}_{action}"]
            : Safe(action);

    public string Outcome(string code) =>
        KnownOutcomes.Contains(code) ? localizer[$"ActionLogOutcome_{code}"] : Safe(code);

    /// <summary>Объект действия: категория очистки, программа автозагрузки, номер проверки.</summary>
    public string Target(ActionLogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var target = record.Target;
        switch (record.Category)
        {
            case ActionLogCategories.Cleanup when Enum.TryParse<CleanupCategory>(target, out var category) && Enum.IsDefined(category):
                return localizer[$"CleanupCategory_{category}"];

            case ActionLogCategories.Startup when !string.IsNullOrEmpty(target):
                var separator = target.IndexOf('|', StringComparison.Ordinal);
                if (separator > 0
                    && Enum.TryParse<StartupSource>(target[..separator], out var source)
                    && Enum.IsDefined(source))
                {
                    return Safe(localizer.Format("ActionLog_Target_Startup", target[(separator + 1)..], localizer[$"StartupSource_{source}"]));
                }

                return Safe(target);

            case ActionLogCategories.History or ActionLogCategories.Report
                when long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var runId):
                return localizer.Format("ActionLog_Target_Run", runId);

            default:
                return string.IsNullOrEmpty(target) ? localizer["ActionLog_NoTarget"] : Safe(target);
        }
    }

    /// <summary>Подробности по строкам: известные поля — с подписями на языке интерфейса, остальные — как есть.</summary>
    public IReadOnlyList<ActionLogField> Details(ActionLogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.Details))
        {
            return [];
        }

        var details = SecretRedactor.Redact(record.Details);
        try
        {
            using var document = JsonDocument.Parse(details);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [new ActionLogField(localizer["ActionLog_Detail_Data"], details)];
            }

            var fields = new List<ActionLogField>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (Describe(record, property) is { } field)
                {
                    fields.Add(field with { Value = Safe(field.Value) });
                }
            }

            return fields;
        }
        catch (JsonException)
        {
            // Не JSON (например, старая запись) — показываем текст после маскировки.
            return [new ActionLogField(localizer["ActionLog_Detail_Data"], details)];
        }
    }

    /// <summary>Подробности одной строкой — для таблицы и CSV.</summary>
    public string DetailsSummary(ActionLogRecord record) =>
        string.Join("; ", Details(record).Select(f => localizer.Format("ActionLog_FieldFormat", f.Label, f.Value)));

    private ActionLogField? Describe(ActionLogRecord record, JsonProperty property)
    {
        var value = property.Value;
        switch (property.Name)
        {
            case "removed" when value.TryGetInt64(out var removed):
                return new(localizer["ActionLog_Detail_Removed"], removed.ToString("N0", localizer.Culture));
            case "bytes" when value.TryGetInt64(out var bytes):
                return new(localizer["ActionLog_Detail_Freed"], localizer.FormatBytes(bytes));
            case "skipped" when value.ValueKind == JsonValueKind.Object:
                var skipped = value.EnumerateObject().Sum(p => p.Value.TryGetInt64(out var n) ? n : 0);
                return skipped == 0 ? null : new(localizer["ActionLog_Detail_Skipped"], skipped.ToString("N0", localizer.Culture));
            case "deleted" when value.TryGetInt64(out var deleted):
                return new(localizer["ActionLog_Detail_Deleted"], deleted.ToString("N0", localizer.Culture));
            case "records" when value.TryGetInt64(out var records):
                return new(localizer["ActionLog_Detail_Records"], records.ToString("N0", localizer.Culture));
            case "reason" when value.ValueKind == JsonValueKind.String:
                var reason = value.GetString() ?? string.Empty;
                return new(localizer["ActionLog_Detail_Reason"],
                    KnownReasons.Contains(reason) ? localizer[$"ActionLogReason_{reason}"] : reason);
            case "command" when value.ValueKind == JsonValueKind.String:
                return new(localizer["ActionLog_Detail_Command"], value.GetString() ?? string.Empty);

            // Источник и имя программы автозагрузки уже показаны в объекте действия.
            case "source" or "Name" when record.Category == ActionLogCategories.Startup:
                return null;

            default:
                return new(property.Name, value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText());
        }
    }

    private static string Safe(string? text) => SecretRedactor.Redact(text);
}
