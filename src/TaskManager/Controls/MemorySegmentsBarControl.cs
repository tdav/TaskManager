using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using TaskManager.Core.Localization;

namespace TaskManager.Controls;

/// <summary>
/// Interactive visual reproduction of the 5-segment Windows 7 Physical Memory diagram from PDF p. 27,
/// showing how the 4 Windows 7 Task Manager counters (Total, Cached, Available, Free) map onto
/// the 5 non-overlapping RAM segments (In Use, Modified, Standby, Free, Hardware Reserved).
/// </summary>
public sealed class MemorySegmentsBarControl : Control
{
    private static readonly IBrush InUseBrush = new SolidColorBrush(Color.FromRgb(92, 184, 92)).ToImmutable();
    private static readonly IBrush ModifiedBrush = new SolidColorBrush(Color.FromRgb(240, 140, 40)).ToImmutable();
    private static readonly IBrush StandbyBrush = new SolidColorBrush(Color.FromRgb(30, 120, 214)).ToImmutable();
    private static readonly IBrush FreeBrush = new SolidColorBrush(Color.FromRgb(60, 200, 214)).ToImmutable();
    private static readonly IBrush ReservedBrush = new SolidColorBrush(Color.FromRgb(158, 158, 158)).ToImmutable();
    private static readonly IBrush TrackLightBrush = new SolidColorBrush(Color.FromRgb(236, 238, 242)).ToImmutable();
    private static readonly IBrush TrackDarkBrush = new SolidColorBrush(Color.FromRgb(42, 46, 56)).ToImmutable();
    private static readonly IPen BorderLightPen = new Pen(new SolidColorBrush(Color.FromRgb(160, 165, 175)).ToImmutable(), 1);
    private static readonly IPen BorderDarkPen = new Pen(new SolidColorBrush(Color.FromRgb(70, 78, 94)).ToImmutable(), 1);
    private static readonly IBrush TextLightModeBrush = new SolidColorBrush(Color.FromRgb(32, 36, 42)).ToImmutable();
    private static readonly IBrush TextDarkModeBrush = new SolidColorBrush(Color.FromRgb(230, 234, 240)).ToImmutable();
    private static readonly IBrush TextWhiteBrush = Brushes.White;

    public MemorySegmentsBarControl()
    {
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public static readonly StyledProperty<long> InUseMbProperty =
        AvaloniaProperty.Register<MemorySegmentsBarControl, long>(nameof(InUseMb));
    public static readonly StyledProperty<long> ModifiedMbProperty =
        AvaloniaProperty.Register<MemorySegmentsBarControl, long>(nameof(ModifiedMb));
    public static readonly StyledProperty<long> StandbyMbProperty =
        AvaloniaProperty.Register<MemorySegmentsBarControl, long>(nameof(StandbyMb));
    public static readonly StyledProperty<long> FreeMbProperty =
        AvaloniaProperty.Register<MemorySegmentsBarControl, long>(nameof(FreeMb));
    public static readonly StyledProperty<long> HardwareReservedMbProperty =
        AvaloniaProperty.Register<MemorySegmentsBarControl, long>(nameof(HardwareReservedMb));

    static MemorySegmentsBarControl()
    {
        AffectsRender<MemorySegmentsBarControl>(
            InUseMbProperty,
            ModifiedMbProperty,
            StandbyMbProperty,
            FreeMbProperty,
            HardwareReservedMbProperty);
    }

    public long InUseMb { get => GetValue(InUseMbProperty); set => SetValue(InUseMbProperty, value); }
    public long ModifiedMb { get => GetValue(ModifiedMbProperty); set => SetValue(ModifiedMbProperty, value); }
    public long StandbyMb { get => GetValue(StandbyMbProperty); set => SetValue(StandbyMbProperty, value); }
    public long FreeMb { get => GetValue(FreeMbProperty); set => SetValue(FreeMbProperty, value); }
    public long HardwareReservedMb { get => GetValue(HardwareReservedMbProperty); set => SetValue(HardwareReservedMbProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
        => new(Math.Max(320, double.IsInfinity(availableSize.Width) ? 560 : availableSize.Width), 202);

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        if (w < 120) return;

        var loc = Localizer.Instance;
        string mbUnit = loc.Language == Core.Models.AppLanguage.Russian ? "МБ" : "MB";
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        IBrush fgBrush = dark ? TextDarkModeBrush : TextLightModeBrush;
        IBrush trackBrush = dark ? TrackDarkBrush : TrackLightBrush;
        IPen borderPen = dark ? BorderDarkPen : BorderLightPen;

        long totalInstalled = Math.Max(1, InUseMb + ModifiedMb + StandbyMb + FreeMb + HardwareReservedMb);
        double labelCol = 135;
        double barLeft = labelCol + 8;
        double barWidth = Math.Max(60, w - barLeft - 8);

        // Legend at top
        var legendItems = new (IBrush Brush, string Text)[]
        {
            (InUseBrush, $"{loc["ResMon_Seg_InUse"]}: {InUseMb} {mbUnit}"),
            (ModifiedBrush, $"{loc["ResMon_Seg_Modified"]}: {ModifiedMb} {mbUnit}"),
            (StandbyBrush, $"{loc["ResMon_Seg_Standby"]}: {StandbyMb} {mbUnit}"),
            (FreeBrush, $"{loc["ResMon_Seg_Free"]}: {FreeMb} {mbUnit}"),
            (ReservedBrush, $"{loc["ResMon_Seg_Reserved"]}: {HardwareReservedMb} {mbUnit}")
        };

        double lx = 4;
        double ly = 3;
        foreach (var item in legendItems)
        {
            var ft = MakeText(item.Text, 13, fgBrush);
            if (lx > 4 && lx + ft.Width + 18 > w)
            {
                lx = 4;
                ly += 21;
            }
            context.DrawRectangle(item.Brush, null, new Rect(lx, ly + 3, 10, 10));
            context.DrawText(ft, new Point(lx + 14, ly));
            lx += ft.Width + 26;
        }

        // Row 1: 5 non-overlapping physical segments
        double y1 = ly + 23;
        context.DrawText(MakeText("5 сегментов ОЗУ", 13.5, fgBrush, FontWeight.SemiBold), new Point(4, y1 + 3));
        context.DrawRectangle(trackBrush, borderPen, new Rect(barLeft, y1, barWidth, 22));

        double wInUse = barWidth * InUseMb / totalInstalled;
        double wMod = barWidth * ModifiedMb / totalInstalled;
        double wStandby = barWidth * StandbyMb / totalInstalled;
        double wFree = barWidth * FreeMb / totalInstalled;
        double wRes = Math.Max(0, barWidth - wInUse - wMod - wStandby - wFree);

        double cx = barLeft;
        DrawSegment(context, InUseBrush, cx, y1, wInUse, 22, $"{InUseMb} {mbUnit}"); cx += wInUse;
        DrawSegment(context, ModifiedBrush, cx, y1, wMod, 22, string.Empty); cx += wMod;
        DrawSegment(context, StandbyBrush, cx, y1, wStandby, 22, $"{StandbyMb} {mbUnit}"); cx += wStandby;
        DrawSegment(context, FreeBrush, cx, y1, wFree, 22, string.Empty); cx += wFree;
        DrawSegment(context, ReservedBrush, cx, y1, wRes, 22, string.Empty);

        // Row 2: Total (Всего) = Installed - HardwareReserved
        long osTotal = InUseMb + ModifiedMb + StandbyMb + FreeMb;
        DrawOverlayRow(context, loc["Perf_Total"], y1 + 29, barLeft, barWidth,
            0, wInUse + wMod + wStandby + wFree, ReservedBrush, $"{osTotal} {mbUnit}", fgBrush, trackBrush, borderPen);

        // Row 3: Cached (Кэшировано) = Modified + Standby
        long cached = ModifiedMb + StandbyMb;
        DrawOverlayRow(context, loc["Perf_Cached"], y1 + 56, barLeft, barWidth,
            wInUse, wMod + wStandby, ModifiedBrush, $"{cached} {mbUnit} ({ModifiedMb} + {StandbyMb})", fgBrush, trackBrush, borderPen);

        // Row 4: Available (Доступно - Win7 New!) = Standby + Free
        long avail = StandbyMb + FreeMb;
        DrawOverlayRow(context, loc["Perf_Available"], y1 + 83, barLeft, barWidth,
            wInUse + wMod, wStandby + wFree, StandbyBrush, $"{avail} {mbUnit} ({StandbyMb} + {FreeMb})", fgBrush, trackBrush, borderPen);

        // Row 5: Free (Свободно)
        DrawOverlayRow(context, loc["Perf_Free"], y1 + 110, barLeft, barWidth,
            wInUse + wMod + wStandby, wFree, FreeBrush, $"{FreeMb} {mbUnit}", fgBrush, trackBrush, borderPen);
    }

    private static void DrawOverlayRow(
        DrawingContext context,
        string rowTitle,
        double y,
        double barLeft,
        double barWidth,
        double segOffset,
        double segWidth,
        IBrush fill,
        string valueLabel,
        IBrush fgBrush,
        IBrush trackBrush,
        IPen borderPen)
    {
        context.DrawText(MakeText(rowTitle, 13, fgBrush), new Point(4, y + 2));
        context.DrawRectangle(trackBrush, borderPen, new Rect(barLeft, y, barWidth, 20));
        if (segWidth > 0.5)
            context.DrawRectangle(fill, null, new Rect(barLeft + segOffset, y + 1, Math.Max(2, segWidth), 18));

        var ft = MakeText(valueLabel, 12.5, segWidth > 120 ? TextWhiteBrush : fgBrush, FontWeight.SemiBold);
        double tx = segWidth > ft.Width + 12
            ? barLeft + segOffset + 6
            : Math.Max(barLeft + 6, barLeft + segOffset - ft.Width - 6);
        tx = Math.Min(tx, Math.Max(barLeft + 6, barLeft + barWidth - ft.Width - 4));
        context.DrawText(ft, new Point(tx, y + 2));
    }

    private static void DrawSegment(DrawingContext ctx, IBrush brush, double x, double y, double w, double h, string label)
    {
        if (w <= 0.4) return;
        ctx.DrawRectangle(brush, null, new Rect(x, y + 1, w, h - 2));
        if (!string.IsNullOrEmpty(label) && w > 58)
        {
            var ft = MakeText(label, 12.5, TextWhiteBrush, FontWeight.SemiBold);
            if (ft.Width + 8 < w)
                ctx.DrawText(ft, new Point(x + (w - ft.Width) / 2, y + 3));
        }
    }

    private static FormattedText MakeText(string text, double size, IBrush brush, FontWeight weight = default)
        => new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, weight == default ? FontWeight.Normal : weight),
            size,
            brush);
}
