using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.Core.Abstractions;

namespace PcDoctor.App.ViewModels;

/// <summary>Вариант темы с локализованным названием.</summary>
public sealed class ThemeOption : ObservableObject
{
    private readonly Localizer _localizer;

    public ThemeOption(AppTheme theme, Localizer localizer)
    {
        Theme = theme;
        _localizer = localizer;
        localizer.CultureChanged += (_, _) => OnPropertyChanged(nameof(Title));
    }

    public AppTheme Theme { get; }

    public string Title => _localizer[$"Settings_Theme_{Theme}"];

    /// <summary>Используется экранными дикторами (UI Automation) как имя пункта списка.</summary>
    public override string ToString() => Title;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly PreferencesService _preferences;
    private readonly ILogger<SettingsViewModel> _logger;

    public SettingsViewModel(
        PreferencesService preferences,
        Localizer localizer,
        ThemeService themeService,
        IAppPaths paths,
        ILogger<SettingsViewModel> logger)
    {
        _preferences = preferences;
        _logger = logger;

        Themes = [.. Enum.GetValues<AppTheme>().Select(t => new ThemeOption(t, localizer))];
        DataDirectory = paths.RootDirectory;
        Version = AppInfo.Version;
        Copyright = AppInfo.Copyright;

        // Начальные значения задаются напрямую в поля свойств, без повторного сохранения.
        SelectedLanguage = Localizer.SupportedLanguages.First(l => l.Code == localizer.Culture.Name);
        SelectedTheme = Themes.First(t => t.Theme == themeService.Current);
        VersionText = FormatVersion(localizer);
        localizer.CultureChanged += (_, _) => VersionText = FormatVersion(localizer);
        _initialized = true;
    }

    private string FormatVersion(Localizer localizer) =>
        $"{localizer.Format("Settings_Version", Version)} · {localizer.Format("Settings_Author", AppInfo.Author)}";

    public string Copyright { get; }

    /// <summary>Открывает страницу исходного кода в браузере — только по нажатию пользователя.</summary>
    [RelayCommand]
    private static void OpenSourceCode()
    {
        using var browser = Process.Start(new ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true });
    }

    /// <summary>Открывает файл с лицензиями сторонних компонентов, поставляемый рядом с программой.</summary>
    [RelayCommand]
    private static void OpenLicenses()
    {
        var notices = Path.Combine(AppContext.BaseDirectory, AppInfo.ThirdPartyNoticesFile);
        if (File.Exists(notices))
        {
            using var viewer = Process.Start(new ProcessStartInfo(notices) { UseShellExecute = true });
        }
    }

    private readonly bool _initialized;

    public static IReadOnlyList<LanguageOption> Languages => Localizer.SupportedLanguages;

    public IReadOnlyList<ThemeOption> Themes { get; }

    public string DataDirectory { get; }

    public string Version { get; }

    [ObservableProperty]
    public partial string VersionText { get; private set; }

    [ObservableProperty]
    public partial LanguageOption SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial ThemeOption SelectedTheme { get; set; }

    async partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (!_initialized || value is null)
        {
            return;
        }

        try
        {
            await _preferences.SetLanguageAsync(value.Code).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Сбой сохранения настройки не критичен — язык уже применён.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSaveFailed(_logger, ex, "language");
        }
    }

    async partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (!_initialized || value is null)
        {
            return;
        }

        try
        {
            await _preferences.SetThemeAsync(value.Theme).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Сбой сохранения настройки не критичен — тема уже применена.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogSaveFailed(_logger, ex, "theme");
        }
    }

    /// <summary>Открывает папку данных в Проводнике (только просмотр).</summary>
    [RelayCommand]
    private void OpenDataFolder()
    {
        if (Directory.Exists(DataDirectory))
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDirectory}\"") { UseShellExecute = true });
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to save {Setting} preference")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception, string setting);
}
