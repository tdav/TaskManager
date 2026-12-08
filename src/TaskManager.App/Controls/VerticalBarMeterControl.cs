using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TaskManager.App.Controls;

/// <summary>
/// Classic Windows 7 Task Manager vertical dual-column segmented LED bar gauge
/// for "Загрузка ЦП" and "Память" with digital readout at the bottom.
/// </summary>
public sealed class VerticalBarMeterControl : Control
{
    private static readonly IBrush BgBrush = new SolidColorBrush(Color.FromRgb(0, 0, 0)).ToImmutable();
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromRgb(130, 135, 144)).ToImmutable(), 1);
    private static readonly IBrush UnlitLedBrush = new SolidColorBrush(Color.FromRgb(0, 68, 0)).ToImmutable();
    private static readonly IBrush LitGreenBrush = new SolidColorBrush(Color.FromRgb(0, 255, 0)).ToImmutable();
    private static readonly IBrush LitRedBrush = new SolidColorBrush(Color.FromRgb(255, 36, 36)).ToImmutable();

    public static readonly StyledProperty<double> ValuePercentProperty =
        AvaloniaProperty.Register<VerticalBarMeterControl, double>(nameof(ValuePercent), 0);

    public static readonly StyledProperty<double> SecondaryPercentProperty =
        AvaloniaProperty.Register<VerticalBarMeterControl, double>(nameof(SecondaryPercent), 0);

    public static readonly StyledProperty<bool> ShowSecondaryProperty =
        AvaloniaProperty.Register<VerticalBarMeterControl, bool>(nameof(ShowSecondary), false);

    public static readonly StyledProperty<string?> DisplayTextProperty =
        AvaloniaProperty.Register<VerticalBarMeterControl, string?>(nameof(DisplayText));

    static VerticalBarMeterControl()
    {
        AffectsRender<VerticalBarMeterControl>(
            ValuePercentProperty,
            SecondaryPercentProperty,
            ShowSecondaryProperty,
            DisplayTextProperty);
    }

    public double ValuePercent
    {
        get => GetValue(ValuePercentProperty);
        set => SetValue(ValuePercentProperty, value);
    }

    public double SecondaryPercent
    {
        get => GetValue(SecondaryPercentProperty);
        set => SetValue(SecondaryPercentProperty, value);
    }

    public bool ShowSecondary
    {
        get => GetValue(ShowSecondaryProperty);
        set => SetValue(ShowSecondaryProperty, value);
    }

    public string? DisplayText
    {
        get => GetValue(DisplayTextProperty);
        set => SetValue(DisplayTextProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w < 16 || h < 24) return;

        context.DrawRectangle(BgBrush, BorderPen, new Rect(0, 0, w, h));

        double textRegionHeight = 22.0;
        double barTop = 8.0;
        double barBottom = Math.Max(barTop + 10, h - textRegionHeight - 4);
        double barAreaHeight = barBottom - barTop;

        double barWidth = Math.Clamp(w * 0.48, 22, 42);
        double barLeft = (w - barWidth) / 2.0;
        double colGap = 2.0;
        double colWidth = (barWidth - colGap) / 2.0;

        const double segHeight = 2.0;
        const double segStep = 3.0;
        int totalSegs = Math.Max(1, (int)(barAreaHeight / segStep));

        double clampedTotal = Math.Clamp(ValuePercent, 0, 100);
        double clampedKernel = ShowSecondary ? Math.Clamp(SecondaryPercent, 0, clampedTotal) : 0;

        int litTotalSegs = (int)Math.Round(clampedTotal / 100.0 * totalSegs);
        int litKernelSegs = (int)Math.Round(clampedKernel / 100.0 * totalSegs);

        for (int s = 0; s < totalSegs; s++)
        {
            double y = barBottom - (s + 1) * segStep;
            IBrush brush = s < litTotalSegs
                ? (s < litKernelSegs ? LitRedBrush : LitGreenBrush)
                : UnlitLedBrush;

            context.DrawRectangle(brush, null, new Rect(barLeft, y, colWidth, segHeight));
            context.DrawRectangle(brush, null, new Rect(barLeft + colWidth + colGap, y, colWidth, segHeight));
        }

        string label = string.IsNullOrWhiteSpace(DisplayText)
            ? $"{(int)Math.Round(clampedTotal)}%"
            : DisplayText;

        var ft = new FormattedText(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            12,
            LitGreenBrush);

        double tx = Math.Max(2, (w - ft.Width) / 2.0);
        double ty = h - ft.Height - 5;
        context.DrawText(ft, new Point(tx, ty));
    }
}
