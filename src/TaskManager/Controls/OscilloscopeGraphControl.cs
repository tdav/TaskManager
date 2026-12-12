using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TaskManager.Controls;

/// <summary>
/// Classic Windows 7 Task Manager high-contrast black &amp; neon-green scrolling oscilloscope chart.
/// Supports primary green curve, secondary red curve (Kernel Times / Bytes Sent),
/// tertiary yellow curve (Bytes Received), and optional UX+ dynamic auto-scaling.
/// </summary>
public sealed class OscilloscopeGraphControl : Control
{
    private static readonly IBrush BgBrush = new SolidColorBrush(Color.FromRgb(0, 0, 0)).ToImmutable();
    private static readonly IPen OuterBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(130, 135, 144)).ToImmutable(), 1);
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 128, 64)).ToImmutable(), 1);
    private static readonly IPen GreenPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 255, 0)).ToImmutable(), 1.35);
    private static readonly IPen RedPen = new Pen(new SolidColorBrush(Color.FromRgb(255, 36, 36)).ToImmutable(), 1.35);
    private static readonly IPen YellowPen = new Pen(new SolidColorBrush(Color.FromRgb(255, 255, 0)).ToImmutable(), 1.35);
    private static readonly IBrush KernelFillBrush = new SolidColorBrush(Color.FromArgb(48, 255, 32, 32)).ToImmutable();
    private static readonly IBrush TotalFillBrush = new SolidColorBrush(Color.FromArgb(26, 0, 255, 0)).ToImmutable();
    private static readonly IBrush OverlayBgBrush = new SolidColorBrush(Color.FromArgb(170, 0, 24, 12)).ToImmutable();
    private static readonly IBrush OverlayTextBrush = new SolidColorBrush(Color.FromRgb(160, 255, 160)).ToImmutable();

    public static readonly StyledProperty<IReadOnlyList<double>?> PrimaryValuesProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, IReadOnlyList<double>?>(nameof(PrimaryValues));

    public static readonly StyledProperty<IReadOnlyList<double>?> SecondaryValuesProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, IReadOnlyList<double>?>(nameof(SecondaryValues));

    public static readonly StyledProperty<IReadOnlyList<double>?> TertiaryValuesProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, IReadOnlyList<double>?>(nameof(TertiaryValues));

    public static readonly StyledProperty<bool> ShowPrimaryProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, bool>(nameof(ShowPrimary), true);

    public static readonly StyledProperty<bool> ShowSecondaryProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, bool>(nameof(ShowSecondary), false);

    public static readonly StyledProperty<bool> ShowTertiaryProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, bool>(nameof(ShowTertiary), false);

    public static readonly StyledProperty<bool> AutoScaleProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, bool>(nameof(AutoScale), false);

    public static readonly StyledProperty<string?> OverlayLabelProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, string?>(nameof(OverlayLabel));

    public static readonly StyledProperty<string?> ScaleBadgeProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, string?>(nameof(ScaleBadge));

    public static readonly StyledProperty<int> GridOffsetProperty =
        AvaloniaProperty.Register<OscilloscopeGraphControl, int>(nameof(GridOffset), 0);

    static OscilloscopeGraphControl()
    {
        AffectsRender<OscilloscopeGraphControl>(
            PrimaryValuesProperty,
            SecondaryValuesProperty,
            TertiaryValuesProperty,
            ShowPrimaryProperty,
            ShowSecondaryProperty,
            ShowTertiaryProperty,
            AutoScaleProperty,
            OverlayLabelProperty,
            ScaleBadgeProperty,
            GridOffsetProperty);
    }

    public IReadOnlyList<double>? PrimaryValues
    {
        get => GetValue(PrimaryValuesProperty);
        set => SetValue(PrimaryValuesProperty, value);
    }

    public IReadOnlyList<double>? SecondaryValues
    {
        get => GetValue(SecondaryValuesProperty);
        set => SetValue(SecondaryValuesProperty, value);
    }

    public IReadOnlyList<double>? TertiaryValues
    {
        get => GetValue(TertiaryValuesProperty);
        set => SetValue(TertiaryValuesProperty, value);
    }

    public bool ShowPrimary
    {
        get => GetValue(ShowPrimaryProperty);
        set => SetValue(ShowPrimaryProperty, value);
    }

    public bool ShowSecondary
    {
        get => GetValue(ShowSecondaryProperty);
        set => SetValue(ShowSecondaryProperty, value);
    }

    public bool ShowTertiary
    {
        get => GetValue(ShowTertiaryProperty);
        set => SetValue(ShowTertiaryProperty, value);
    }

    public bool AutoScale
    {
        get => GetValue(AutoScaleProperty);
        set => SetValue(AutoScaleProperty, value);
    }

    public string? OverlayLabel
    {
        get => GetValue(OverlayLabelProperty);
        set => SetValue(OverlayLabelProperty, value);
    }

    public string? ScaleBadge
    {
        get => GetValue(ScaleBadgeProperty);
        set => SetValue(ScaleBadgeProperty, value);
    }

    public int GridOffset
    {
        get => GetValue(GridOffsetProperty);
        set => SetValue(GridOffsetProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w < 8 || h < 8) return;

        var rect = new Rect(0, 0, w, h);
        context.DrawRectangle(BgBrush, OuterBorderPen, rect);

        using (context.PushClip(new Rect(1, 1, w - 2, h - 2)))
        {
            // 1. Classic 12px dark-green scrolling grid
            const int cell = 12;
            int xShift = ((GridOffset % cell) + cell) % cell;

            for (double y = cell; y < h - 1; y += cell)
                context.DrawLine(GridPen, new Point(1, y + 0.5), new Point(w - 1, y + 0.5));

            for (double x = w - 1 - xShift; x > 1; x -= cell)
                context.DrawLine(GridPen, new Point(x + 0.5, 1), new Point(x + 0.5, h - 1));

            // 2. Determine Y-axis ceiling (100% canonical, or auto-scaled ceiling for low-utilization 1Gbps links)
            double maxScale = 100.0;
            if (AutoScale)
            {
                double peak = 0.5;
                if (ShowPrimary && PrimaryValues is { Count: > 0 })
                    peak = Math.Max(peak, PrimaryValues.Max());
                if (ShowSecondary && SecondaryValues is { Count: > 0 })
                    peak = Math.Max(peak, SecondaryValues.Max());
                if (ShowTertiary && TertiaryValues is { Count: > 0 })
                    peak = Math.Max(peak, TertiaryValues.Max());

                maxScale = peak switch
                {
                    <= 1.0 => 1.0,
                    <= 5.0 => 5.0,
                    <= 10.0 => 10.0,
                    <= 25.0 => 25.0,
                    <= 50.0 => 50.0,
                    _ => 100.0
                };
            }

            // 3. Draw curves right-aligned (newest sample on the right, 2.5 px per tick)
            if (ShowPrimary && PrimaryValues is { Count: > 0 })
                DrawSeries(context, PrimaryValues, maxScale, w, h, GreenPen, TotalFillBrush);

            if (ShowTertiary && TertiaryValues is { Count: > 0 })
                DrawSeries(context, TertiaryValues, maxScale, w, h, YellowPen, null);

            if (ShowSecondary && SecondaryValues is { Count: > 0 })
                DrawSeries(context, SecondaryValues, maxScale, w, h, RedPen, KernelFillBrush);

            // 4. Optional top-left / top-right labels
            double labelRight = 4;
            if (!string.IsNullOrWhiteSpace(OverlayLabel))
            {
                var ft = new FormattedText(
                    OverlayLabel,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    13,
                    OverlayTextBrush);
                if (ft.Width + 16 <= w && ft.Height + 5 <= h)
                {
                    labelRight = ft.Width + 12;
                    context.DrawRectangle(OverlayBgBrush, null, new Rect(4, 3, ft.Width + 8, ft.Height + 2));
                    context.DrawText(ft, new Point(8, 4));
                }
            }

            string? badge = ScaleBadge;
            if (string.IsNullOrEmpty(badge) && AutoScale && maxScale < 100.0)
                badge = $"0–{maxScale:0}%";

            if (!string.IsNullOrWhiteSpace(badge))
            {
                var ft = new FormattedText(
                    badge,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    12.5,
                    OverlayTextBrush);
                double bx = w - ft.Width - 12;
                if (bx >= labelRight && ft.Height + 5 <= h)
                {
                    context.DrawRectangle(OverlayBgBrush, null, new Rect(bx, 3, ft.Width + 8, ft.Height + 2));
                    context.DrawText(ft, new Point(bx + 4, 4));
                }
            }
        }
    }

    private static void DrawSeries(
        DrawingContext context,
        IReadOnlyList<double> values,
        double maxScale,
        double width,
        double height,
        IPen pen,
        IBrush? areaFill)
    {
        const double stepX = 3.0;
        int maxPoints = Math.Max(2, (int)Math.Ceiling((width - 2) / stepX) + 1);
        int count = values.Count;
        int startIdx = Math.Max(0, count - maxPoints);
        // Missing samples break the curve without drawing a false fall to zero.
        while (startIdx < count)
        {
            while (startIdx < count && !double.IsFinite(values[startIdx])) startIdx++;
            int end = startIdx;
            while (end < count && double.IsFinite(values[end])) end++;
            if (end > startIdx)
                DrawSegment(context, values, maxScale, width - (count - end) * stepX, height, pen,
                    areaFill, startIdx, end - startIdx, stepX);
            startIdx = end;
        }
    }

    private static void DrawSegment(DrawingContext context, IReadOnlyList<double> values, double maxScale,
        double width, double height, IPen pen, IBrush? areaFill, int startIdx, int visibleCount, double stepX)
    {
        double plotTop = 2.0;
        double plotBottom = height - 2.0;
        double plotHeight = Math.Max(1.0, plotBottom - plotTop);

        if (visibleCount == 1)
        {
            double val = Math.Clamp(values[startIdx] / maxScale, 0.0, 1.0);
            double y = plotBottom - val * plotHeight;
            context.DrawLine(pen, new Point(width - 6, y), new Point(width - 1, y));
            return;
        }

        var geometry = new StreamGeometry();
        using (var gc = geometry.Open())
        {
            Point firstPt = default;
            Point lastPt = default;

            for (int i = 0; i < visibleCount; i++)
            {
                double v = Math.Clamp(values[startIdx + i] / maxScale, 0.0, 1.0);
                double x = (width - 1) - (visibleCount - 1 - i) * stepX;
                double y = plotBottom - v * plotHeight;
                var pt = new Point(x, y);

                if (i == 0)
                {
                    firstPt = pt;
                    gc.BeginFigure(pt, isFilled: false);
                }
                else
                {
                    gc.LineTo(pt);
                }
                lastPt = pt;
            }
            gc.EndFigure(isClosed: false);

            if (areaFill is not null)
            {
                var fillGeo = new StreamGeometry();
                using (var fgc = fillGeo.Open())
                {
                    fgc.BeginFigure(new Point(firstPt.X, plotBottom), isFilled: true);
                    for (int i = 0; i < visibleCount; i++)
                    {
                        double v = Math.Clamp(values[startIdx + i] / maxScale, 0.0, 1.0);
                        double x = (width - 1) - (visibleCount - 1 - i) * stepX;
                        double y = plotBottom - v * plotHeight;
                        fgc.LineTo(new Point(x, y));
                    }
                    fgc.LineTo(new Point(lastPt.X, plotBottom));
                    fgc.EndFigure(isClosed: true);
                }
                context.DrawGeometry(areaFill, null, fillGeo);
            }
        }

        context.DrawGeometry(null, pen, geometry);
    }
}
