using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Settings;

namespace PcDoctor.App.Services;

/// <summary>
/// Загружает и сохраняет пользовательские предпочтения (язык, тема) в SQLite и применяет их к интерфейсу.
/// </summary>
public sealed partial class PreferencesService(
    ISettingsStore store,
    Localizer localizer,
    ThemeService themeService,
    ILogger<PreferencesService> logger)
{
    public async Task LoadAndApplyAsync()
    {
        var language = await store.GetAsync(SettingKeys.UiLanguage).ConfigureAwait(true);
        var theme = await store.GetAsync(SettingKeys.UiTheme).ConfigureAwait(true);

        localizer.SetLanguage(Localizer.IsSupported(language) ? language! : Localizer.DefaultLanguage);
        themeService.Apply(ThemeService.Parse(theme));
        LogPreferencesApplied(logger, localizer.Culture.Name, themeService.Current);
    }

    public async Task SetLanguageAsync(string code)
    {
        localizer.SetLanguage(code);
        await store.SetAsync(SettingKeys.UiLanguage, localizer.Culture.Name).ConfigureAwait(true);
    }

    public async Task SetThemeAsync(AppTheme theme)
    {
        themeService.Apply(theme);
        await store.SetAsync(SettingKeys.UiTheme, theme.ToString()).ConfigureAwait(true);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences applied: language {Language}, theme {Theme}")]
    private static partial void LogPreferencesApplied(ILogger logger, string language, AppTheme theme);
}
