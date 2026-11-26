using System.Windows.Threading;

namespace PcDoctor.App.Tests;

/// <summary>
/// Выполнение кода в отдельном STA-потоке с диспетчером WPF — как в настоящем окне.
/// Нужно для ViewModel, использующих ListCollectionView.
/// </summary>
internal static class UiThread
{
    public static void Run(Func<Task> action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var frame = new DispatcherFrame();
            var task = action();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            try
            {
                task.GetAwaiter().GetResult();
            }
#pragma warning disable CA1031 // Исключение переносится в поток теста.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new InvalidOperationException("UI thread action failed", error);
        }
    }
}
