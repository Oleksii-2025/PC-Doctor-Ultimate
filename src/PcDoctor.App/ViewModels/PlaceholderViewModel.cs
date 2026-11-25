using CommunityToolkit.Mvvm.ComponentModel;
using PcDoctor.App.Localization;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Временная страница для разделов, которые ещё не реализованы.
/// </summary>
public sealed class PlaceholderViewModel : ObservableObject
{
    private readonly string _titleKey;
    private readonly Localizer _localizer;

    public PlaceholderViewModel(string titleKey, string glyph, Localizer localizer)
    {
        _titleKey = titleKey;
        _localizer = localizer;
        Glyph = glyph;
        localizer.CultureChanged += (_, _) => OnPropertyChanged(nameof(Title));
    }

    public string Title => _localizer[_titleKey];

    public string Glyph { get; }
}
