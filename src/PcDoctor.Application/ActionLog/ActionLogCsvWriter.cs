using System.Globalization;
using System.Text;
using PcDoctor.Core.ActionLog;
using PcDoctor.Core.Security;

namespace PcDoctor.Application.ActionLog;

/// <summary>
/// Как записи журнала превращаются в строки CSV: заголовки и значения ячеек на языке интерфейса.
/// Реализация с локализацией появится в приложении; здесь — только контракт и формат по умолчанию.
/// </summary>
public interface IActionLogCsvFormat
{
    /// <summary>Культура интерфейса: от неё зависит разделитель столбцов.</summary>
    CultureInfo Culture { get; }

    IReadOnlyList<string> Headers { get; }

    /// <summary>Значения ячеек строки; их число должно совпадать с числом заголовков.</summary>
    IReadOnlyList<string?> FormatRow(ActionLogRecord record);
}

/// <summary>Формат без локализации: коды категорий и результатов как есть, время — местное, ISO-подобное.</summary>
public sealed class DefaultActionLogCsvFormat(CultureInfo culture) : IActionLogCsvFormat
{
    public CultureInfo Culture { get; } = culture ?? throw new ArgumentNullException(nameof(culture));

    public IReadOnlyList<string> Headers { get; } = ["Id", "Time", "Category", "Action", "Target", "Outcome", "Details"];

    public IReadOnlyList<string?> FormatRow(ActionLogRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return
        [
            record.Id.ToString(CultureInfo.InvariantCulture),
            record.TimestampUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
            record.Category,
            record.Action,
            record.Target,
            record.Outcome,
            record.Details,
        ];
    }
}

/// <summary>
/// Запись журнала в CSV: UTF-8 с BOM (Excel правильно открывает кириллицу), строки CRLF,
/// каждое поле в кавычках с удвоением внутренних кавычек (RFC 4180), защита от формульных
/// инъекций и повторная маскировка секретов в каждой ячейке данных.
/// </summary>
public static class ActionLogCsvWriter
{
    /// <summary>UTF-8 с BOM.</summary>
    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

    /// <summary>
    /// Разделитель по культуре: там, где запятая — десятичный разделитель (ru, fr, …), Excel ждёт «;»,
    /// иначе — «,».
    /// </summary>
    public static char GetSeparator(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ',';
    }

    public static async Task<int> WriteAsync(
        Stream output, IActionLogCsvFormat format, IEnumerable<ActionLogRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(records);

        var separator = GetSeparator(format.Culture);
        var columns = format.Headers.Count;
        var count = 0;

        var writer = new StreamWriter(output, Encoding, bufferSize: 16 * 1024, leaveOpen: true) { NewLine = "\r\n" };
        await using (writer.ConfigureAwait(false))
        {
            await writer.WriteLineAsync(FormatLine(format.Headers, separator, redact: false).AsMemory(), cancellationToken).ConfigureAwait(false);

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cells = format.FormatRow(record);
                if (cells.Count != columns)
                {
                    throw new InvalidOperationException($"CSV row has {cells.Count} cells, expected {columns}.");
                }

                await writer.WriteLineAsync(FormatLine(cells, separator, redact: true).AsMemory(), cancellationToken).ConfigureAwait(false);
                count++;
            }

            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    private static string FormatLine(IReadOnlyList<string?> cells, char separator, bool redact)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(separator);
            }

            var value = cells[i] ?? string.Empty;
            builder.Append(EscapeField(redact ? SecretRedactor.Redact(value) : value));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Поле CSV: значение, которое табличный редактор принял бы за формулу, получает префикс «'»;
    /// затем поле заключается в кавычки, внутренние кавычки удваиваются. Переводы строк остаются
    /// внутри кавычек, как разрешает RFC 4180.
    /// </summary>
    public static string EscapeField(string? value)
    {
        var text = NeutralizeFormula(value ?? string.Empty);
        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>Защита от формульных инъекций (рекомендация OWASP): первые символы = + - @ TAB CR.</summary>
    public static string NeutralizeFormula(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
    }
}
