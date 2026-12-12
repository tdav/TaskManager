using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TaskManager.Core.Services;

namespace TaskManager.Controls;

internal static class LayoutPersistence
{
    public static void RestoreWindow(Window window, WindowPlacement saved)
    {
        double width = Math.Max(window.MinWidth, saved.WindowWidth);
        double height = Math.Max(window.MinHeight, saved.WindowHeight);
        var screen = saved.WindowX is int px && saved.WindowY is int py
            ? window.Screens.ScreenFromPoint(new PixelPoint(px, py)) ?? window.Screens.Primary
            : window.Screens.Primary;
        if (screen is { WorkingArea.Width: > 0, WorkingArea.Height: > 0 })
        {
            var area = screen.WorkingArea;
            double scale = screen.Scaling;
            width = Math.Min(width, area.Width / scale);
            height = Math.Min(height, area.Height / scale);
            if (saved.WindowX is int x && saved.WindowY is int y)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = new PixelPoint(
                    Math.Clamp(x, area.X, Math.Max(area.X, area.Right - (int)Math.Ceiling(width * scale))),
                    Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(height * scale))));
            }
        }
        window.Width = width;
        window.Height = height;
        window.WindowState = saved.Maximized ? WindowState.Maximized : WindowState.Normal;
    }

    public static void TrackWindow(Window window, Func<WindowPlacement?> placement, Action changed)
    {
        void Capture()
        {
            if (!window.IsVisible || placement() is not { } saved) return;
            if (window.WindowState == WindowState.Normal)
            {
                saved.WindowX = window.Position.X;
                saved.WindowY = window.Position.Y;
                if (double.IsFinite(window.Width)) saved.WindowWidth = window.Width;
                if (double.IsFinite(window.Height)) saved.WindowHeight = window.Height;
                saved.Maximized = false;
            }
            else if (window.WindowState == WindowState.Maximized)
                saved.Maximized = true;
            changed();
        }

        window.PositionChanged += (_, _) => Capture();
        window.SizeChanged += (_, _) => Capture();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.WidthProperty
                || e.Property == Window.HeightProperty) Capture();
        };
        window.Closing += (_, _) => Capture();
    }

    private static string Id(DataGridColumn column) => column.Tag!.ToString()!;

    public static void TrackGrid(DataGrid grid, Action capture)
    {
        grid.ColumnReordered += (_, _) => capture();
        grid.ColumnDisplayIndexChanged += (_, _) =>
        {
            if (grid.IsVisible) Dispatcher.UIThread.Post(capture, DispatcherPriority.Background);
        };
        grid.AddHandler(InputElement.PointerReleasedEvent, (_, args) =>
        {
            if (args.Source is Visual source && source.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) != null)
                Dispatcher.UIThread.Post(capture, DispatcherPriority.Background);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        grid.Sorting += (_, _) => Dispatcher.UIThread.Post(capture, DispatcherPriority.Background);
    }

    public static void CaptureGrid(DataGrid grid, TableLayout layout, bool staticColumns = false)
    {
        if (staticColumns)
            layout.Order = grid.Columns.OrderBy(c => c.DisplayIndex).Select(Id).ToList();

        foreach (var column in grid.Columns)
        {
            // Preserve flexible columns as stars until explicitly resized to a fixed width.
            if (column.Width.IsAbsolute && column.Width.Value > 0)
                layout.Widths[Id(column)] = column.Width.Value;
        }

        if (grid.CollectionView is not { } view) return;
        var sort = view.SortDescriptions.OfType<DataGridComparerSortDescription>().FirstOrDefault();
        var sorted = sort == null ? null : grid.Columns.FirstOrDefault(c => ReferenceEquals(c.CustomSortComparer, sort.SourceComparer));
        layout.SortColumn = sorted == null ? null : Id(sorted);
        layout.Descending = sort?.Direction == ListSortDirection.Descending;
    }

    public static void RestoreGrid(DataGrid grid, TableLayout layout)
    {
        int index = 0;
        foreach (string id in layout.Order.Distinct())
        {
            if (grid.Columns.FirstOrDefault(c => Id(c) == id) is { } column)
                column.DisplayIndex = index++;
        }

        foreach (var column in grid.Columns)
        {
            if (layout.Widths.TryGetValue(Id(column), out double width) && width > 0 && double.IsFinite(width))
                column.Width = new DataGridLength(Math.Max(column.MinWidth, width));
            if (layout.SortColumn == Id(column))
                column.Sort(layout.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        }
    }
}
