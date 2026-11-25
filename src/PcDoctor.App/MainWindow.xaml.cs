using System.Windows;
using PcDoctor.App.ViewModels;

namespace PcDoctor.App;

public partial class MainWindow
{
    private const double MaxWorkAreaFraction = 0.92;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        FitToWorkArea();
    }

    /// <summary>
    /// При крупном масштабе экрана (150 % и выше) окно по умолчанию может не поместиться —
    /// уменьшаем его до рабочей области, не нарушая минимальных размеров.
    /// </summary>
    private void FitToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width * MaxWorkAreaFraction));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height * MaxWorkAreaFraction));
    }
}
