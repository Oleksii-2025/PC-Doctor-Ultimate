namespace PcDoctor.App.ViewModels;

/// <summary>
/// Страница, которой нужно загрузить данные при переходе на неё.
/// </summary>
public interface INavigationAware
{
    Task OnNavigatedToAsync();
}
