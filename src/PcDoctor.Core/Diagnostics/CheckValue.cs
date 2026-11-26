using System.Globalization;

namespace PcDoctor.Core.Diagnostics;

public enum CheckValueKind
{
    /// <summary>Проценты 0–100.</summary>
    Percent,

    /// <summary>Размер в байтах.</summary>
    Bytes,

    /// <summary>Целое число (количество).</summary>
    Count,

    /// <summary>Готовый текст, не переводится (имя диска, процесса).</summary>
    Text,

    /// <summary>Ключ локализации — переводится при отображении.</summary>
    TextKey,

    /// <summary>Момент времени (UTC, ISO 8601 в <see cref="CheckValue.Text"/>).</summary>
    Time,

    /// <summary>Температура в °C.</summary>
    Celsius,
}

/// <summary>
/// Значение-аргумент для текста результата проверки. Хранится в нейтральном виде,
/// форматируется на языке интерфейса в момент отображения — поэтому отчёт,
/// сохранённый на русском, корректно показывается и после смены языка.
/// </summary>
public sealed record CheckValue(CheckValueKind Kind, double Number = 0, string? Text = null)
{
    public static CheckValue Percent(double value) => new(CheckValueKind.Percent, value);

    public static CheckValue Bytes(long value) => new(CheckValueKind.Bytes, value);

    public static CheckValue Count(int value) => new(CheckValueKind.Count, value);

    public static CheckValue Celsius(double value) => new(CheckValueKind.Celsius, value);

    public static CheckValue Plain(string text) => new(CheckValueKind.Text, Text: text);

    public static CheckValue Key(string localizationKey) => new(CheckValueKind.TextKey, Text: localizationKey);

    public static CheckValue Time(DateTimeOffset value) =>
        new(CheckValueKind.Time, Text: value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
}
