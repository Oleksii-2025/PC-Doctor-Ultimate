using CommunityToolkit.Mvvm.ComponentModel;
using PcDoctor.App.Localization;

namespace PcDoctor.App.ViewModels;

/// <summary>
/// Пункт бокового меню. Страница создаётся при первом переходе и затем переиспользуется.
/// </summary>
public sealed partial class NavigationItemViewModel : ObservableObject
{
    private readonly string _titleKey;
    private readonly Localizer _localizer;
    private readonly Lazy<object> _page;

    public NavigationItemViewModel(string titleKey, string glyph, Type pageType, Func<object> pageFactory, Localizer localizer)
    {
        _titleKey = titleKey;
        _localizer = localizer;
        _page = new Lazy<object>(pageFactory);
        Glyph = glyph;
        PageType = pageType;
        localizer.CultureChanged += (_, _) => OnPropertyChanged(nameof(Title));
    }

    public event EventHandler? Selected;

    public string Title => _localizer[_titleKey];

    /// <summary>Символ шрифта Segoe Fluent Icons.</summary>
    public string Glyph { get; }

    /// <summary>Тип ViewModel страницы — для программной навигации.</summary>
    public Type PageType { get; }

    public object Page => _page.Value;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
        {
            Selected?.Invoke(this, EventArgs.Empty);
        }
    }
}
