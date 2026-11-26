using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Раздел «Диагностика»: запуск проверки и подробные результаты по категориям.
/// </summary>
public sealed class DiagnosticsViewModel : ObservableObject, INavigationAware
{
    public DiagnosticsViewModel(DiagnosticsSessionViewModel session, Localizer localizer)
    {
        Session = session;
        session.PropertyChanged += OnSessionChanged;
        localizer.CultureChanged += (_, _) => Rebuild();
        Rebuild();
    }

    public DiagnosticsSessionViewModel Session { get; }

    public ObservableCollection<ResultGroup> Groups { get; } = [];

    public Task OnNavigatedToAsync() => Session.LoadAsync();

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiagnosticsSessionViewModel.Report))
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        Groups.Clear();
        if (Session.Report is { } report)
        {
            foreach (var group in Session.Formatter.Group(report.Results))
            {
                Groups.Add(group);
            }
        }
    }
}
