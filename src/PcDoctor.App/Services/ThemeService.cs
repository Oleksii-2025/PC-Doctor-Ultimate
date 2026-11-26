using System.Windows;

namespace PcDoctor.App.Services;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Переключает встроенную Fluent-тему WPF (стиль Windows 11).
/// </summary>
public sealed class ThemeService
{
    public AppTheme Current { get; private set; } = AppTheme.System;

    public static AppTheme Parse(string? value) =>
        Enum.TryParse<AppTheme>(value, ignoreCase: true, out var theme) && Enum.IsDefined(theme)
            ? theme
            : AppTheme.System;

    public void Apply(AppTheme theme)
    {
        Current = theme;

        // Приложения ещё (или уже) нет — например, при завершении или в тестах: тема просто запоминается.
        if (System.Windows.Application.Current is not { } application)
        {
            return;
        }

        application.ThemeMode = theme switch
        {
            AppTheme.Light => ThemeMode.Light,
            AppTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }
}
