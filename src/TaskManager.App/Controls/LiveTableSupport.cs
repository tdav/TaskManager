using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TaskManager.Core.Localization;

namespace TaskManager.App.Controls;

/// <summary>
/// Lightweight virtualized DataGrid cell presenter that updates formatted text in-place
/// when a row raises INotifyPropertyChanged, avoiding row recreation and visual flicker.
/// </summary>
public sealed class LiveMetricTextBlock<TRow> : TextBlock where TRow : class
{
    private readonly Func<TRow, Localizer, string> valueFormatter;
    private readonly Func<TRow, string>? tooltipFormatter;
    private INotifyPropertyChanged? subscribedRow;
    private bool isInVisualTree;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public LiveMetricTextBlock(
        Func<TRow, Localizer, string> valueFormatter,
        Func<TRow, string>? tooltipFormatter,
        bool rightAligned)
    {
        this.valueFormatter = valueFormatter;
        this.tooltipFormatter = tooltipFormatter;

        VerticalAlignment = VerticalAlignment.Center;
        TextAlignment = rightAligned ? TextAlignment.Right : TextAlignment.Left;
        HorizontalAlignment = rightAligned ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        TextTrimming = TextTrimming.CharacterEllipsis;
        Margin = new Thickness(3, 0);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.isInVisualTree = true;
        RebindRow(DataContext as TRow);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        this.isInVisualTree = false;
        UnsubscribeCurrent();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.isInVisualTree)
            RebindRow(DataContext as TRow);
        else
            ApplyFormattedValues(DataContext as TRow);
    }

    private void RebindRow(TRow? row)
    {
        UnsubscribeCurrent();
        ApplyFormattedValues(row);

        if (row is INotifyPropertyChanged notifier)
        {
            this.subscribedRow = notifier;
            notifier.PropertyChanged += OnRowPropertyChanged;
        }
    }

    private void UnsubscribeCurrent()
    {
        if (this.subscribedRow is not null)
        {
            this.subscribedRow.PropertyChanged -= OnRowPropertyChanged;
            this.subscribedRow = null;
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is TRow row)
            ApplyFormattedValues(row);
    }

    private void ApplyFormattedValues(TRow? row)
    {
        if (row is null)
        {
            if (!string.IsNullOrEmpty(Text))
                Text = string.Empty;
            return;
        }

        string nextText = this.valueFormatter(row, Localizer.Instance);
        if (!string.Equals(Text, nextText, StringComparison.Ordinal))
            Text = nextText;

        if (this.tooltipFormatter is not null)
        {
            string nextTip = this.tooltipFormatter(row);
            if (!string.Equals(ToolTip.GetTip(this) as string, nextTip, StringComparison.Ordinal))
                ToolTip.SetTip(this, nextTip);
        }
    }
}

/// <summary>
/// Tracks user scroll gestures on one or more DataGrids to pause live list mutations while
/// actively scrolling, and anchors scrollbar offsets across incremental collection updates.
/// </summary>
public sealed class DataGridScrollStabilizer : IDisposable
{
    private readonly List<DataGrid> trackedGrids = [];
    private readonly Dictionary<DataGrid, ScrollSnapshot> capturedOffsets = [];
    private readonly Action<bool> scrollActivityCallback;
    private readonly DispatcherTimer wheelIdleTimer;
    private bool isScrollThumbHeld;
    private bool isWheelCoolingDown;
    private bool isDisposed;

    private readonly record struct ScrollSnapshot(
        ScrollBar? VerticalBar,
        double VerticalValue,
        ScrollBar? HorizontalBar,
        double HorizontalValue);

    public bool IsActivelyScrolling => this.isScrollThumbHeld || this.isWheelCoolingDown;

    public DataGridScrollStabilizer(Action<bool> scrollActivityCallback)
    {
        this.scrollActivityCallback = scrollActivityCallback;
        this.wheelIdleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(420)
        };
        this.wheelIdleTimer.Tick += OnWheelIdleTimerTick;
    }

    public void Attach(DataGrid grid)
    {
        this.trackedGrids.Add(grid);
        grid.AddHandler(InputElement.PointerWheelChangedEvent, OnGridPointerWheelChanged, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        grid.AddHandler(InputElement.PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        grid.AddHandler(InputElement.PointerReleasedEvent, OnGridPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        grid.AddHandler(InputElement.PointerCaptureLostEvent, OnGridPointerCaptureLost, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public void CaptureOffsets()
    {
        this.capturedOffsets.Clear();
        for (int i = 0; i < this.trackedGrids.Count; i++)
        {
            var grid = this.trackedGrids[i];
            if (!grid.IsVisible)
                continue;

            ScrollBar? vBar = null;
            ScrollBar? hBar = null;
            foreach (var sb in grid.GetVisualDescendants().OfType<ScrollBar>())
            {
                if (sb.Name == "PART_VerticalScrollbar")
                    vBar = sb;
                else if (sb.Name == "PART_HorizontalScrollbar")
                    hBar = sb;
            }

            if (vBar is not null || hBar is not null)
            {
                this.capturedOffsets[grid] = new ScrollSnapshot(
                    vBar,
                    vBar?.Value ?? 0.0,
                    hBar,
                    hBar?.Value ?? 0.0);
            }
        }
    }

    public void RestoreOffsets()
    {
        foreach (var pair in this.capturedOffsets)
        {
            var snap = pair.Value;
            if (snap.VerticalBar is { } vBar && snap.VerticalValue > 0 && Math.Abs(vBar.Value - snap.VerticalValue) > 0.5)
            {
                double clampedV = Math.Clamp(snap.VerticalValue, vBar.Minimum, Math.Max(vBar.Minimum, vBar.Maximum));
                vBar.Value = clampedV;
            }

            if (snap.HorizontalBar is { } hBar && snap.HorizontalValue > 0 && Math.Abs(hBar.Value - snap.HorizontalValue) > 0.5)
            {
                double clampedH = Math.Clamp(snap.HorizontalValue, hBar.Minimum, Math.Max(hBar.Minimum, hBar.Maximum));
                hBar.Value = clampedH;
            }
        }
        this.capturedOffsets.Clear();
    }

    private void OnGridPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        this.isWheelCoolingDown = true;
        this.wheelIdleTimer.Stop();
        this.wheelIdleTimer.Start();
        PublishScrollState();
    }

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsInsideScrollBar(e.Source as Visual, sender as Visual))
        {
            this.isScrollThumbHeld = true;
            PublishScrollState();
        }
    }

    private void OnGridPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (this.isScrollThumbHeld)
        {
            this.isScrollThumbHeld = false;
            PublishScrollState();
        }
    }

    private void OnGridPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (this.isScrollThumbHeld)
        {
            this.isScrollThumbHeld = false;
            PublishScrollState();
        }
    }

    private void OnWheelIdleTimerTick(object? sender, EventArgs e)
    {
        this.wheelIdleTimer.Stop();
        this.isWheelCoolingDown = false;
        PublishScrollState();
    }

    private void PublishScrollState()
    {
        if (!this.isDisposed)
            this.scrollActivityCallback(IsActivelyScrolling);
    }

    private static bool IsInsideScrollBar(Visual? source, Visual? root)
    {
        Visual? cur = source;
        while (cur is not null && cur != root)
        {
            if (cur is ScrollBar)
                return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    public void Dispose()
    {
        if (this.isDisposed)
            return;
        this.isDisposed = true;
        this.wheelIdleTimer.Stop();
        this.wheelIdleTimer.Tick -= OnWheelIdleTimerTick;
        this.capturedOffsets.Clear();
    }
}
