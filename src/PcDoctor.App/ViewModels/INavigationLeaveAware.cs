namespace PcDoctor.App.ViewModels;

/// <summary>
/// Страница, которой нужно освободить ресурсы (таймеры, фоновые операции), когда пользователь уходит с неё.
/// Вызывается в потоке интерфейса и не должна блокировать его.
/// </summary>
public interface INavigationLeaveAware
{
    void OnNavigatedFrom();
}
