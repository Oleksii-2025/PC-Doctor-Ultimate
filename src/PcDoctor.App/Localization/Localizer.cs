using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace PcDoctor.App.Localization;

/// <summary>Язык интерфейса, доступный пользователю.</summary>
public sealed record LanguageOption(string Code, string NativeName)
{
    /// <summary>Используется экранными дикторами (UI Automation) как имя пункта списка.</summary>
    public override string ToString() => NativeName;
}

/// <summary>
/// Источник локализованных строк с переключением языка «на лету».
/// XAML привязывается к индексатору через <see cref="LocExtension"/>; при смене языка
/// все привязки обновляются через уведомление <c>Item[]</c>.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    public const string DefaultLanguage = "ru-RU";

    private static readonly ResourceManager Strings =
        new("PcDoctor.App.Resources.Strings", typeof(Localizer).Assembly);

    private Localizer()
    {
        Culture = CultureInfo.GetCultureInfo(DefaultLanguage);
    }

    public static Localizer Instance { get; } = new();

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("ru-RU", "Русский"),
        new("en-US", "English"),
        new("fr-FR", "Français"),
    ];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Срабатывает после смены языка — для пересчёта строк, сформированных во ViewModel.</summary>
    public event EventHandler? CultureChanged;

    public CultureInfo Culture { get; private set; }

    public string this[string key] => Strings.GetString(key, Culture) ?? $"[{key}]";

    public string Format(string key, params object?[] args) =>
        string.Format(Culture, this[key], args);

    public static bool IsSupported(string? code) =>
        code is not null && SupportedLanguages.Any(l => l.Code == code);

    public void SetLanguage(string code)
    {
        var culture = CultureInfo.GetCultureInfo(IsSupported(code) ? code : DefaultLanguage);
        if (Equals(culture, Culture))
        {
            return;
        }

        Culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Размер в байтах в удобочитаемом виде с локализованными единицами (ГБ / GB / Go).</summary>
    public string FormatBytes(long bytes)
    {
        string[] units = ["Unit_Byte", "Unit_KB", "Unit_MB", "Unit_GB", "Unit_TB"];
        double value = Math.Max(bytes, 0);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var format = unit == 0 || value >= 100 ? "0" : "0.#";
        return $"{value.ToString(format, Culture)} {this[units[unit]]}";
    }
}
