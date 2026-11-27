using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace PcDoctor.App.Views;

public partial class CleanupConfirmationOverlay
{
    public CleanupConfirmationOverlay()
    {
        InitializeComponent();
        IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>
    /// При открытии фокус переходит на «Отмена» (действие по умолчанию): клавиатурный фокус не остаётся
    /// на недоступной странице под окном, а Enter и Esc отменяют, а не выполняют очистку.
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Keyboard.Focus(CancelButton));
        }
    }
}
