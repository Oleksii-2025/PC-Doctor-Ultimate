namespace PcDoctor.App.Services;

/// <summary>
/// Переход между разделами из ViewModel (например, с главного экрана к результатам диагностики).
/// </summary>
public interface INavigator
{
    void NavigateTo<TPageViewModel>()
        where TPageViewModel : class;
}
