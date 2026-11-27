using System.Globalization;
using System.Text;
using PcDoctor.Application.ActionLog;
using PcDoctor.Core.ActionLog;

namespace PcDoctor.Core.Tests.ActionLog;

/// <summary>Stage 1.2.2: формат CSV журнала действий.</summary>
public class ActionLogCsvWriterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private static ActionLogRecord Record(string? target = "UserTemp", string? details = null, string category = "Cleanup", string action = "MoveToRecycleBin") =>
        new(1, T0, category, action, target, "Completed", details);

    /// <summary>Формат с заданными ячейками — проверяет запись, а не форматирование записей.</summary>
    private sealed class CellsFormat(CultureInfo culture, params string?[] cells) : IActionLogCsvFormat
    {
        public CultureInfo Culture { get; } = culture;

        public IReadOnlyList<string> Headers { get; } = [.. cells.Select((_, i) => $"H{i}")];

        public IReadOnlyList<string?> FormatRow(ActionLogRecord record) => cells;
    }

    private static async Task<byte[]> WriteBytesAsync(IActionLogCsvFormat format, IEnumerable<ActionLogRecord> records, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        await ActionLogCsvWriter.WriteAsync(stream, format, records, ct);
        return stream.ToArray();
    }

    private static async Task<string> WriteTextAsync(IActionLogCsvFormat format, params ActionLogRecord[] records)
    {
        var bytes = await WriteBytesAsync(format, records);
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }

    /// <summary>Разбор CSV по RFC 4180 — чтобы проверить, что запись читается обратно без потерь.</summary>
    private static List<List<string>> Parse(string text, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
                i++;
            }
            else
            {
                field.Append(c);
            }
        }

        Assert.False(quoted, "unterminated quoted field");
        Assert.Equal(0, field.Length);
        return rows;
    }

    [Theory]
    [InlineData("ru-RU", ';')]
    [InlineData("fr-FR", ';')]
    [InlineData("de-DE", ';')]
    [InlineData("en-US", ',')]
    [InlineData("en-GB", ',')]
    [InlineData("", ',')]
    public void Separator_FollowsCultureDecimalSeparator(string culture, char expected) =>
        Assert.Equal(expected, ActionLogCsvWriter.GetSeparator(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public async Task File_StartsWithUtf8Bom_AndUsesCrLf()
    {
        var bytes = await WriteBytesAsync(new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("en-US")), [Record()]);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length); // заголовок + 1 запись
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyJournal_WritesOnlyHeader()
    {
        var text = await WriteTextAsync(new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("en-US")));

        Assert.Equal("\"Id\",\"Time\",\"Category\",\"Action\",\"Target\",\"Outcome\",\"Details\"\r\n", text);
    }

    [Fact]
    public async Task DefaultFormat_WritesAllColumns_WithCultureSeparator()
    {
        var text = await WriteTextAsync(new DefaultActionLogCsvFormat(CultureInfo.GetCultureInfo("ru-RU")),
            Record(details: """{"removed":312}"""));

        var rows = Parse(text, ';');
        Assert.Equal(["Id", "Time", "Category", "Action", "Target", "Outcome", "Details"], rows[0]);
        Assert.Equal("1", rows[1][0]);
        Assert.Equal(T0.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), rows[1][1]);
        Assert.Equal(["Cleanup", "MoveToRecycleBin", "UserTemp", "Completed", """{"removed":312}"""], rows[1].Skip(2));
    }

    [Fact]
    public async Task Quotes_Separators_AndNewlines_RoundTrip()
    {
        string[] tricky = ["say \"hi\"", "a;b", "a,b", "line1\r\nline2", "only\nlf", "\"", ""];
        foreach (var culture in new[] { "ru-RU", "en-US" })
        {
            var format = new CellsFormat(CultureInfo.GetCultureInfo(culture), tricky);
            var text = await WriteTextAsync(format, Record());

            var rows = Parse(text, ActionLogCsvWriter.GetSeparator(format.Culture));
            Assert.Equal(2, rows.Count);
            Assert.Equal(tricky, rows[1]);
        }
    }

    [Fact]
    public void EscapeField_FollowsRfc4180()
    {
        Assert.Equal("\"plain\"", ActionLogCsvWriter.EscapeField("plain"));
        Assert.Equal("\"a \"\"b\"\" c\"", ActionLogCsvWriter.EscapeField("a \"b\" c"));
        Assert.Equal("\"\"", ActionLogCsvWriter.EscapeField(null));
        Assert.Equal("\"x\r\ny\"", ActionLogCsvWriter.EscapeField("x\r\ny"));
    }

    [Fact]
    public async Task Cyrillic_IsPreserved()
    {
        const string text = "Временные файлы пользователя «Тест» — ёжик";
        var csv = await WriteTextAsync(new CellsFormat(CultureInfo.GetCultureInfo("ru-RU"), text, "Очистка"), Record());

        Assert.Equal([text, "Очистка"], Parse(csv, ';')[1]);
    }

    [Theory]
    [InlineData("=1+1")]
    [InlineData("+SUM(A1)")]
    [InlineData("-2+3")]
    [InlineData("@cmd")]
    [InlineData("\t=HYPERLINK(\"http://x\")")]
    [InlineData("\r=1")]
    [InlineData("=cmd|' /C calc'!A0")]
    public async Task FormulaLikeValues_AreNeutralized(string value)
    {
        var csv = await WriteTextAsync(new CellsFormat(CultureInfo.GetCultureInfo("en-US"), value), Record());

        var cell = Parse(csv, ',')[1][0];
        Assert.Equal("'" + value, cell);
    }

    [Theory]
    [InlineData("1+1")]
    [InlineData(" =1")]
    [InlineData("a=b")]
    [InlineData("user@example")]
    public void HarmlessValues_AreNotChanged(string value) =>
        Assert.Equal(value, ActionLogCsvWriter.NeutralizeFormula(value));

    [Fact]
    public async Task SecretsInCells_AreMaskedAgain()
    {
        var csv = await WriteTextAsync(new CellsFormat(CultureInfo.GetCultureInfo("en-US"),
            "app.exe --token abc123", """{"password":"hunter2"}""", "https://user:pa55@host/x"), Record());

        Assert.DoesNotContain("abc123", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("pa55", csv, StringComparison.Ordinal);
        Assert.Contains("***", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_StopsWriting()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WriteBytesAsync(new DefaultActionLogCsvFormat(CultureInfo.InvariantCulture), [Record()], cts.Token));
    }

    [Fact]
    public async Task RowWithWrongCellCount_IsRejected()
    {
        var format = new MismatchFormat();

        await Assert.ThrowsAsync<InvalidOperationException>(() => WriteBytesAsync(format, [Record()]));
    }

    private sealed class MismatchFormat : IActionLogCsvFormat
    {
        public CultureInfo Culture => CultureInfo.InvariantCulture;

        public IReadOnlyList<string> Headers { get; } = ["A", "B"];

        public IReadOnlyList<string?> FormatRow(ActionLogRecord record) => ["only one"];
    }
}
