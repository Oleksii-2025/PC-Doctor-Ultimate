using System.Windows;
using System.Windows.Threading;

namespace PcDoctor.App.Views;

public partial class ActionLogClearOverlay
{
    public ActionLogClearOverlay()
    {
        InitializeComponent();
    }

    /// <summary>При открытии диалога фокус — на «Отмена»: случайный Enter или пробел ничего не удаляет.</summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() => CancelButton.Focus(), DispatcherPriority.Input);
        }
    }
}
