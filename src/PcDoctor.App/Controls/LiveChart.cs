using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PcDoctor.App.Controls;

/// <summary>
/// Лёгкий график 0–100 % для мониторинга: сетка, подписи осей, линия и заливка под ней.
/// Самая новая точка — у правого края; ширина окна по времени задаётся <see cref="Capacity"/> точек.
/// Пропуски (<c>null</c>) разрывают линию. Без сторонних библиотек.
/// </summary>
public sealed class LiveChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double?>), typeof(LiveChart),
        new FrameworkPropertyMetadata(Array.Empty<double?>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(LiveChart),
        new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(LiveChart),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush), typeof(Brush), typeof(LiveChart),
        new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush), typeof(Brush), typeof(LiveChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StartLabelProperty = DependencyProperty.Register(
        nameof(StartLabel), typeof(string), typeof(LiveChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MiddleLabelProperty = DependencyProperty.Register(
        nameof(MiddleLabel), typeof(string), typeof(LiveChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EndLabelProperty = DependencyProperty.Register(
        nameof(EndLabel), typeof(string), typeof(LiveChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double LabelFontSize = 11;
    private const double AxisGap = 6;

    static LiveChart()
    {
        // Шрифт подписей наследуется от окна, как у текста.
        TextElement.FontFamilyProperty.AddOwner(typeof(LiveChart), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    }

    public IReadOnlyList<double?> Values
    {
        get => (IReadOnlyList<double?>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public Brush GridBrush
    {
        get => (Brush)GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public Brush LabelBrush
    {
        get => (Brush)GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    /// <summary>Подпись левого края оси времени, например «−2 мин».</summary>
    public string StartLabel
    {
        get => (string)GetValue(StartLabelProperty);
        set => SetValue(StartLabelProperty, value);
    }

    public string MiddleLabel
    {
        get => (string)GetValue(MiddleLabelProperty);
        set => SetValue(MiddleLabelProperty, value);
    }

    /// <summary>Подпись правого края — «сейчас».</summary>
    public string EndLabel
    {
        get => (string)GetValue(EndLabelProperty);
        set => SetValue(EndLabelProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FormattedText Text(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, LabelFontSize, LabelBrush, pixelsPerDip);

        // Область построения: слева — подписи процентов, снизу — подписи времени.
        var yLabels = new[] { (100, Text("100 %")), (50, Text("50 %")), (0, Text("0 %")) };
        var labelWidth = yLabels.Max(l => l.Item2.Width);
        var timeHeight = Text("0").Height;
        var plot = new Rect(labelWidth + AxisGap, timeHeight / 2, Math.Max(0, ActualWidth - labelWidth - AxisGap), Math.Max(0, ActualHeight - (timeHeight * 1.5) - AxisGap));
        if (plot.Width < 10 || plot.Height < 10)
        {
            return;
        }

        double Y(double percent) => plot.Bottom - (Math.Clamp(percent, 0, 100) / 100 * plot.Height);

        // Сетка 0/25/50/75/100 % и подписи.
        var gridPen = FreezeIfPossible(new Pen(GridBrush, 1));
        var minorPen = FreezeIfPossible(new Pen(GridBrush, 1) { DashStyle = DashStyles.Dot });
        foreach (var percent in new[] { 0, 25, 50, 75, 100 })
        {
            var y = Snap(Y(percent));
            drawingContext.DrawLine(percent % 50 == 0 ? gridPen : minorPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        foreach (var (percent, label) in yLabels)
        {
            drawingContext.DrawText(label, new Point(labelWidth - label.Width, Y(percent) - (label.Height / 2)));
        }

        // Подписи времени: левый край, середина, «сейчас».
        var timeY = plot.Bottom + AxisGap;
        if (!string.IsNullOrEmpty(StartLabel))
        {
            drawingContext.DrawText(Text(StartLabel), new Point(plot.Left, timeY));
        }

        if (!string.IsNullOrEmpty(MiddleLabel))
        {
            var middle = Text(MiddleLabel);
            drawingContext.DrawText(middle, new Point(plot.Left + ((plot.Width - middle.Width) / 2), timeY));
        }

        if (!string.IsNullOrEmpty(EndLabel))
        {
            var end = Text(EndLabel);
            drawingContext.DrawText(end, new Point(plot.Right - end.Width, timeY));
        }

        DrawSeries(drawingContext, plot, Y);
    }

    private void DrawSeries(DrawingContext drawingContext, Rect plot, Func<double, double> y)
    {
        var values = Values;
        var capacity = Math.Max(2, Capacity);
        if (values is null || values.Count == 0)
        {
            return;
        }

        // Самая новая точка у правого края; шаг — ширина / (ёмкость − 1).
        var step = plot.Width / (capacity - 1);
        var offset = capacity - Math.Min(values.Count, capacity);
        var skip = Math.Max(0, values.Count - capacity);

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lineContext = line.Open())
        using (var areaContext = area.Open())
        {
            var segment = new List<Point>();
            void Flush()
            {
                if (segment.Count == 1)
                {
                    // Одиночная точка — короткий штрих, чтобы её было видно.
                    var p = segment[0];
                    lineContext.BeginFigure(new Point(p.X - 1.5, p.Y), false, false);
                    lineContext.LineTo(new Point(p.X + 1.5, p.Y), true, true);
                }
                else if (segment.Count > 1)
                {
                    lineContext.BeginFigure(segment[0], false, false);
                    lineContext.PolyLineTo(segment.Skip(1).ToList(), true, true);

                    areaContext.BeginFigure(new Point(segment[0].X, plot.Bottom), true, true);
                    areaContext.PolyLineTo(segment.Append(new Point(segment[^1].X, plot.Bottom)).ToList(), false, true);
                }

                segment.Clear();
            }

            for (var i = skip; i < values.Count; i++)
            {
                if (values[i] is double value && !double.IsNaN(value) && !double.IsInfinity(value))
                {
                    segment.Add(new Point(plot.Left + ((offset + i - skip) * step), y(value)));
                }
                else
                {
                    Flush();
                }
            }

            Flush();
        }

        line.Freeze();
        area.Freeze();

        // Кисти темы (например, цвет акцента Windows) могут быть связаны с системой и не «замораживаются»:
        // заливку строим из текущего цвета, а перо замораживаем, только если это возможно.
        var color = LineBrush is SolidColorBrush solid ? solid.Color : Colors.DodgerBlue;
        var fill = new SolidColorBrush(color) { Opacity = 0.15 };
        fill.Freeze();
        drawingContext.DrawGeometry(fill, null, area);

        var pen = FreezeIfPossible(new Pen(LineBrush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        drawingContext.PushClip(new RectangleGeometry(new Rect(plot.Left - 2, plot.Top - 2, plot.Width + 4, plot.Height + 4)));
        drawingContext.DrawGeometry(null, pen, line);
        drawingContext.Pop();
    }

    private static double Snap(double value) => Math.Round(value) + 0.5;

    private static T FreezeIfPossible<T>(T freezable)
        where T : Freezable
    {
        if (freezable.CanFreeze)
        {
            freezable.Freeze();
        }

        return freezable;
    }
}
