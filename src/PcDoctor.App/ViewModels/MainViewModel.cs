using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Оболочка приложения: боковое меню и текущая страница.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, INavigator
{
    private readonly ILogger<MainViewModel> _logger;

    public MainViewModel(IServiceProvider services, Localizer localizer, ILogger<MainViewModel> logger)
    {
        _logger = logger;

        NavigationItemViewModel Page<T>(string titleKey, string glyph)
            where T : notnull =>
            new(titleKey, glyph, typeof(T), () => services.GetRequiredService<T>(), localizer);

        NavigationItemViewModel Placeholder(string titleKey, string glyph) =>
            new(titleKey, glyph, typeof(PlaceholderViewModel), () => new PlaceholderViewModel(titleKey, glyph, localizer), localizer);

        MenuItems =
        [
            Page<DashboardViewModel>("Nav_Dashboard", ""),
            Page<DiagnosticsViewModel>("Nav_Diagnostics", ""),
            Page<MonitoringViewModel>("Nav_Monitoring", ""),
            Page<CleanupViewModel>("Nav_Cleanup", ""),
            Page<StartupViewModel>("Nav_Startup", ""),
            Page<HistoryViewModel>("Nav_CheckHistory", ""),
            Placeholder("Nav_History", ""),
        ];

        FooterItems =
        [
            Page<SettingsViewModel>("Nav_Settings", ""),
        ];

        foreach (var item in MenuItems.Concat(FooterItems))
        {
            item.Selected += OnItemSelected;
        }
    }

    public ObservableCollection<NavigationItemViewModel> MenuItems { get; }

    public ObservableCollection<NavigationItemViewModel> FooterItems { get; }

    [ObservableProperty]
    public partial object? CurrentPage { get; private set; }

    /// <summary>Открывает главный экран (Dashboard).</summary>
    public void Initialize() => MenuItems[0].IsSelected = true;

    public void NavigateTo<TPageViewModel>()
        where TPageViewModel : class
    {
        var item = MenuItems.Concat(FooterItems).FirstOrDefault(i => i.PageType == typeof(TPageViewModel));
        if (item is not null)
        {
            item.IsSelected = true;
        }
    }

    private async void OnItemSelected(object? sender, EventArgs e)
    {
        if (sender is not NavigationItemViewModel selected)
        {
            return;
        }

        // Меню разделено на два списка — выбранным может быть только один пункт.
        foreach (var item in MenuItems.Concat(FooterItems).Where(i => i != selected))
        {
            item.IsSelected = false;
        }

        try
        {
            var page = selected.Page;
            if (!ReferenceEquals(CurrentPage, page) && CurrentPage is INavigationLeaveAware leaving)
            {
                leaving.OnNavigatedFrom();
            }

            CurrentPage = page;
            if (page is INavigationAware aware)
            {
                await aware.OnNavigatedToAsync().ConfigureAwait(true);
            }
        }
#pragma warning disable CA1031 // Ошибка страницы не должна ронять оболочку — логируем.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNavigationFailed(_logger, ex, selected.Title);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Navigation to {Page} failed")]
    private static partial void LogNavigationFailed(ILogger logger, Exception exception, string page);
}
