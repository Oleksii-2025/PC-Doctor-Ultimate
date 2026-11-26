using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Diagnostics;

namespace PcDoctor.Core.Reports;

/// <summary>Поле «название — значение» в сводке отчёта.</summary>
public sealed record ReportField(string Label, string Value);

/// <summary>Строка таблицы; <see cref="Severity"/> задаёт цвет первой ячейки.</summary>
public sealed record ReportRow(Severity Severity, IReadOnlyList<string> Cells);

/// <summary>Раздел отчёта: заголовок, таблица и необязательное примечание.</summary>
public sealed record ReportSection(string Title, IReadOnlyList<string> Columns, IReadOnlyList<ReportRow> Rows, string? Note = null);

/// <summary>
/// Содержимое отчёта, уже переведённое на язык интерфейса. Не зависит от формата вывода:
/// построение текста (с локализацией) и отрисовка PDF разделены.
/// </summary>
/// <param name="PageLabelFormat">Подпись номера страницы с плейсхолдерами {0} (страница) и {1} (всего).</param>
public sealed record ReportDocument(
    string ApplicationName,
    string Title,
    string Subtitle,
    int Score,
    string ScoreStatus,
    Severity ScoreSeverity,
    IReadOnlyList<ReportField> Summary,
    string? Note,
    IReadOnlyList<ReportSection> Sections,
    string FooterText,
    string PageLabelFormat,
    string CultureName);

/// <summary>Отрисовка отчёта в PDF.</summary>
public interface IPdfReportWriter
{
    /// <exception cref="IOException">Ошибка записи в поток.</exception>
    void Write(ReportDocument document, Stream output);
}

/// <summary>
/// Построение содержимого отчёта по сохранённой проверке — только из сохранённых данных,
/// без обращения к текущему состоянию компьютера.
/// </summary>
public interface IReportContentBuilder
{
    ReportDocument Build(StoredDiagnosticRun run, DateTimeOffset generatedUtc);
}

public enum ReportExportStatus
{
    Success,

    /// <summary>Проверка не найдена в истории.</summary>
    NotFound,

    /// <summary>Файл уже существует, а перезапись не подтверждена — ничего не изменено.</summary>
    OverwriteNotConfirmed,

    /// <summary>Неверный путь (не .pdf, неполный путь, папки нет).</summary>
    InvalidPath,
    AccessDenied,

    /// <summary>Существующий файл открыт в другой программе (например, в просмотрщике PDF) — ничего не изменено.</summary>
    FileInUse,

    /// <summary>Ошибка формирования или записи PDF. История не затронута.</summary>
    Failed,
}

public sealed record ReportExportResult(ReportExportStatus Status, string? Path = null)
{
    public bool Succeeded => Status == ReportExportStatus.Success;
}
