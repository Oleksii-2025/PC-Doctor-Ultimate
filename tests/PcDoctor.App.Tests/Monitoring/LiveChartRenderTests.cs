using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcDoctor.App.Controls;

namespace PcDoctor.App.Tests.Monitoring;

/// <summary>
/// Настоящая отрисовка графика. Регрессия: кисть темы (цвет акцента Windows) связана с системой и не «замораживается»;
/// раньше Freeze() бросал исключение при каждой перерисовке, что в окне приводило к каскаду ошибок и аварии.
/// </summary>
public class LiveChartRenderTests
{
    /// <summary>Источник цвета для привязки — делает кисть «незамораживаемой», как кисти темы.</summary>
    private sealed class ColorSource
    {
        public Color Color { get; set; } = Color.FromRgb(0x00, 0x67, 0xC0);
    }

    private static SolidColorBrush BoundBrush()
    {
        var brush = new SolidColorBrush();
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding(nameof(ColorSource.Color)) { Source = new ColorSource() });
        Assert.False(brush.CanFreeze);
        return brush;
    }

    private static int RenderAndCountInk(IReadOnlyList<double?> values, Brush lineBrush, Brush gridBrush)
    {
        var chart = new LiveChart
        {
            Width = 400,
            Height = 160,
            Capacity = 120,
            Values = values,
            LineBrush = lineBrush,
            GridBrush = gridBrush,
            LabelBrush = Brushes.Gray,
            StartLabel = "−2 мин",
            MiddleLabel = "−1 мин",
            EndLabel = "сейчас",
        };
        chart.Measure(new Size(400, 160));
        chart.Arrange(new Rect(0, 0, 400, 160));

        var bitmap = new RenderTargetBitmap(400, 160, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        var pixels = new byte[400 * 160 * 4];
        bitmap.CopyPixels(pixels, 400 * 4, 0);
        return Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[(i * 4) + 3] != 0);
    }

    private static void OnStaThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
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
            throw new InvalidOperationException("Rendering failed", error);
        }
    }

    [Fact]
    public void ThemeBrushesThatCannotBeFrozen_RenderWithoutErrors()
    {
        OnStaThread(() =>
        {
            var empty = RenderAndCountInk([], BoundBrush(), BoundBrush());
            var withSeries = RenderAndCountInk([10, 35, 80, null, 55, 60], BoundBrush(), BoundBrush());

            Assert.True(withSeries > empty, "the series must be drawn");
        });
    }

    [Fact]
    public void GapsSinglePointsAndOverflowingHistory_AreRendered()
    {
        OnStaThread(() =>
        {
            double?[] many = [.. Enumerable.Range(0, 500).Select(i => (double?)(i % 100))];
            double?[] odd = [null, 50, null, null, double.NaN, 101, -5, null];

            Assert.True(RenderAndCountInk(many, Brushes.DodgerBlue, Brushes.LightGray) > 0);
            Assert.True(RenderAndCountInk(odd, Brushes.DodgerBlue, Brushes.LightGray) > 0);
        });
    }
}
