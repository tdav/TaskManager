using System.Collections;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Collections;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using TaskManager.Controls;
using TaskManager.ViewModels;
using TaskManager.Views.Dialogs;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _subscribedVm;
    private ResourceMonitorWindow? _openResMon;
    private bool _resetting;
    private readonly Dictionary<DataGridColumn, DataGridLength> _initialWidths = [];
    private readonly DataGridScrollStabilizer tableScrollStabilizer;

    public MainWindow()
    {
        this.tableScrollStabilizer = new DataGridScrollStabilizer(active => ViewModel?.SetTableScrollInteraction(active));
        InitializeComponent();
        WireStaticControlEvents();
    }

    public MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedVm is not null)
        {
            _subscribedVm.LayoutReset -= ResetLayout;
            _subscribedVm.ProcessColumnsChanged -= RebuildProcessColumns;
            _subscribedVm.NetworkColumnsChanged -= RebuildNetworkColumns;
            _subscribedVm.ServiceSortKeysChanged -= RefreshServiceSort;
            _subscribedVm.ProcessMetricSortKeysChanged -= RefreshProcessMetricSort;
            _subscribedVm.BeforeTablesSync -= this.tableScrollStabilizer.CaptureOffsets;
            _subscribedVm.AfterTablesSync -= this.tableScrollStabilizer.RestoreOffsets;
            _subscribedVm.RequestMinimizeWindow -= MinimizeWindow;
            _subscribedVm.RequestExitApplication -= Close;
            _subscribedVm.RequestConfirmationAsync -= HandleConfirmAsync;
            _subscribedVm.RequestMessageDialogAsync -= HandleMessageAsync;
            _subscribedVm.RequestNewTaskDialogAsync -= HandleNewTaskAsync;
            _subscribedVm.RequestSelectColumnsDialogAsync -= HandleSelectColumnsAsync;
            _subscribedVm.RequestSetAffinityDialogAsync -= HandleSetAffinityAsync;
            _subscribedVm.RequestProcessPropertiesDialogAsync -= HandleProcessPropertiesAsync;
            _subscribedVm.RequestSendMessageDialogAsync -= HandleSendMessageAsync;
            _subscribedVm.RequestResourceMonitorWindowAsync -= HandleResourceMonitorAsync;
            _subscribedVm.RequestHelpOrAboutDialogAsync -= HandleHelpOrAboutAsync;
            _subscribedVm.PropertyChanged -= OnVmPropertyChanged;
        }

        _subscribedVm = ViewModel;
        if (_subscribedVm is not null)
        {
            LayoutPersistence.RestoreWindow(this, _subscribedVm.Settings);
            ApplyTinyFootprintChrome(_subscribedVm.IsTinyFootprintMode);
            _subscribedVm.LayoutReset += ResetLayout;

            _subscribedVm.ProcessColumnsChanged += RebuildProcessColumns;
            _subscribedVm.NetworkColumnsChanged += RebuildNetworkColumns;
            _subscribedVm.ServiceSortKeysChanged += RefreshServiceSort;
            _subscribedVm.ProcessMetricSortKeysChanged += RefreshProcessMetricSort;
            _subscribedVm.BeforeTablesSync += this.tableScrollStabilizer.CaptureOffsets;
            _subscribedVm.AfterTablesSync += this.tableScrollStabilizer.RestoreOffsets;
            _subscribedVm.RequestMinimizeWindow += MinimizeWindow;
            _subscribedVm.RequestExitApplication += Close;
            _subscribedVm.RequestConfirmationAsync += HandleConfirmAsync;
            _subscribedVm.RequestMessageDialogAsync += HandleMessageAsync;
            _subscribedVm.RequestNewTaskDialogAsync += HandleNewTaskAsync;
            _subscribedVm.RequestSelectColumnsDialogAsync += HandleSelectColumnsAsync;
            _subscribedVm.RequestSetAffinityDialogAsync += HandleSetAffinityAsync;
            _subscribedVm.RequestProcessPropertiesDialogAsync += HandleProcessPropertiesAsync;
            _subscribedVm.RequestSendMessageDialogAsync += HandleSendMessageAsync;
            _subscribedVm.RequestResourceMonitorWindowAsync += HandleResourceMonitorAsync;
            _subscribedVm.RequestHelpOrAboutDialogAsync += HandleHelpOrAboutAsync;
            _subscribedVm.PropertyChanged += OnVmPropertyChanged;

            _resetting = true;
            RebuildProcessColumns();
            RebuildNetworkColumns();
            _resetting = false;
            if (IsVisible) RestoreTables();
        }
    }

    private void WireStaticControlEvents()
    {
        // File -> New Task (inspects Ctrl modifier for secret Win7 cmd/terminal hatch! PDF p. 6)
        MenuNewTaskItem.Click += async (_, _) =>
        {
            if (ViewModel is null) return;
            await ViewModel.OpenNewTaskAsync(ViewModel.IsCtrlFreezeActive);
        };
        AppNewTaskButton.Click += async (_, _) =>
        {
            if (ViewModel is null) return;
            await ViewModel.OpenNewTaskAsync(ViewModel.IsCtrlFreezeActive);
        };

        // View -> Update Speed
        MenuSpeedHigh.Click += (_, _) => ViewModel?.SetUpdateSpeed(UpdateSpeed.High);
        MenuSpeedNormal.Click += (_, _) => ViewModel?.SetUpdateSpeed(UpdateSpeed.Normal);
        MenuSpeedLow.Click += (_, _) => ViewModel?.SetUpdateSpeed(UpdateSpeed.Low);
        MenuSpeedPaused.Click += (_, _) => ViewModel?.SetUpdateSpeed(UpdateSpeed.Paused);

        // View -> CPU History
        MenuCpuAllInOne.Click += (_, _) => ViewModel?.SetCpuHistoryMode(false);
        MenuCpuPerCore.Click += (_, _) => ViewModel?.SetCpuHistoryMode(true);

        // Windows menu & Applications context menu
        MenuWinTileHoriz.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.TileHorizontally);
        MenuWinTileVert.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.TileVertically);
        MenuWinMinimize.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Minimize);
        MenuWinMaximize.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Maximize);
        MenuWinCascade.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Cascade);

        CtxAppTileHoriz.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.TileHorizontally);
        CtxAppTileVert.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.TileVertically);
        CtxAppMinimize.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Minimize);
        CtxAppMaximize.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Maximize);
        CtxAppCascade.Click += (_, _) => ViewModel?.ArrangeWindows(WindowArrangeMode.Cascade);

        // Process Priority context menu (6 levels — PDF p. 23)
        CtxPrioRealtime.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.Realtime); };
        CtxPrioHigh.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.High); };
        CtxPrioAboveNormal.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.AboveNormal); };
        CtxPrioNormal.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.Normal); };
        CtxPrioBelowNormal.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.BelowNormal); };
        CtxPrioLow.Click += async (_, _) => { if (ViewModel is not null) await ViewModel.SetProcessPriorityAsync(ProcessPriorityLevel.Low); };

        ConfigureServiceSorting();
        string[] serviceIds = ["Name", "Pid", "Description", "Status", "Group"];
        for (int i = 0; i < serviceIds.Length; i++)
            ServicesGrid.Columns[i].Tag = serviceIds[i];
        ApplicationsGrid.Columns[0].Tag = "Task";
        ApplicationsGrid.Columns[1].Tag = "Status";
        ApplicationsGrid.Columns[0].CustomSortComparer = new TypedRowComparer<ApplicationRowViewModel>(a => a.TaskTitle);
        ApplicationsGrid.Columns[1].CustomSortComparer = new TypedRowComparer<ApplicationRowViewModel>(a => a.StatusText);
        foreach (var col in ApplicationsGrid.Columns.Concat(ServicesGrid.Columns))
            _initialWidths[col] = col.Width;

        LayoutPersistence.TrackWindow(this, () => ViewModel?.Settings, () => ViewModel?.ScheduleSave());
        foreach (var grid in new[] { ApplicationsGrid, ServicesGrid, ProcessesGrid, NetworkingGrid })
            LayoutPersistence.TrackGrid(grid, CaptureTables);

        Opened += (_, _) =>
        {
            RestoreTables();
            if (ViewModel?.Settings.ResourceMonitorOpen == true)
                _ = HandleResourceMonitorAsync();
        };

        PerformanceRootGrid.SizeChanged += (_, e) =>
        {
            PerformanceMetrics.Classes.Set("compact", e.NewSize.Height < 445);
            bool narrow = e.NewSize.Width < 620;
            PerformanceMetrics.Classes.Set("narrow", narrow);
            PerformanceMetrics.ColumnDefinitions[0].Width = new GridLength(narrow ? 1.08 : 1, GridUnitType.Star);
            PerformanceMetrics.ColumnDefinitions[1].Width = new GridLength(narrow ? 1.18 : 1, GridUnitType.Star);
            PerformanceMetrics.ColumnDefinitions[2].Width = new GridLength(narrow ? 1.20 : 1, GridUnitType.Star);
        };

        this.tableScrollStabilizer.Attach(ApplicationsGrid);
        this.tableScrollStabilizer.Attach(ProcessesGrid);
        this.tableScrollStabilizer.Attach(ServicesGrid);
        this.tableScrollStabilizer.Attach(NetworkingGrid);

        // Tiny Footprint Mode gesture: double-tap on outer border / oscilloscopes (PDF p. 5)
        AddHandler(DoubleTappedEvent, OnWindowDoubleTapped, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnWindowPointerPressedForDrag, RoutingStrategies.Tunnel);
    }

    private void OnAcceleratorSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid panel) return;
        bool compact = e.NewSize.Width < 352;
        panel.ColumnDefinitions[0].Width = new GridLength(compact ? 72 : 132);
        panel.Classes.Set("compact", compact);
        panel.Classes.Set("tiny", e.NewSize.Width < 208);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsTinyFootprintMode) && ViewModel is not null)
        {
            ApplyTinyFootprintChrome(ViewModel.IsTinyFootprintMode);
            ViewModel.Settings.TinyFootprint = ViewModel.IsTinyFootprintMode;
            ViewModel.ScheduleSave();
        }
    }

    public void ApplyTinyFootprintChrome(bool tiny)
    {
        WindowDecorations = tiny ? WindowDecorations.BorderOnly : WindowDecorations.Full;
        MainTabs.Padding = tiny ? new Thickness(2) : new Thickness(6);
        MainTabs.Margin = tiny ? new Thickness(0) : new Thickness(6, 4, 6, 4);
        MainTabs.BorderThickness = tiny ? new Thickness(0) : new Thickness(1);
    }

    private void OnWindowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is null) return;

        // Only toggle Tiny Footprint when double-clicking empty frame/margin or oscilloscope graph (never inside DataGrid rows/buttons/textboxes)
        if (e.Source is Visual src)
        {
            Visual? cur = src;
            while (cur is not null && cur != this)
            {
                if (cur is DataGrid or Button or CheckBox or TextBox or MenuItem or TabItem)
                    return;
                if (cur is OscilloscopeGraphControl or VerticalBarMeterControl)
                {
                    ViewModel.ToggleTinyFootprint();
                    e.Handled = true;
                    return;
                }
                cur = cur.GetVisualParent();
            }

            ViewModel.ToggleTinyFootprint();
            e.Handled = true;
        }
    }

    private void OnWindowPointerPressedForDrag(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel?.IsTinyFootprintMode == true &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            e.ClickCount == 1 &&
            e.Source is not Button and not TextBox and not CheckBox)
        {
            BeginMoveDrag(e);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (ViewModel is null) return;

        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            ViewModel.IsCtrlFreezeActive = true;
        }
        else if (e.Key == Key.F5)
        {
            _ = ViewModel.RefreshNowAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            if (ViewModel.IsProcessesTab)
            {
                _ = ViewModel.EndSelectedProcessAsync();
                e.Handled = true;
            }
            else if (ViewModel.IsApplicationsTab)
            {
                _ = ViewModel.EndApplicationTaskAsync();
                e.Handled = true;
            }
        }
        else if (ViewModel.IsTinyFootprintMode)
        {
            // Tiny Footprint keyboard controls (PDF p. 5): Left/Right switches tabs, Esc restores or exits
            if (e.Key == Key.Left)
            {
                ViewModel.CycleTab(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                ViewModel.CycleTab(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ViewModel.ToggleTinyFootprint();
                e.Handled = true;
            }
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (ViewModel is not null && e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            ViewModel.IsCtrlFreezeActive = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty && ViewModel is not null)
        {
            // Hide When Minimized -> removes taskbar entry, leaving live CPU histogram in System Tray (PDF pp. 5, 7)
            if (WindowState == WindowState.Minimized && ViewModel.HideWhenMinimized)
                ShowInTaskbar = false;
            else if (WindowState != WindowState.Minimized)
                ShowInTaskbar = true;
        }
    }

    private void RestoreTables()
    {
        if (ViewModel?.Settings is not { } settings) return;
        LayoutPersistence.RestoreGrid(ApplicationsGrid, settings.ApplicationsTable);
        LayoutPersistence.RestoreGrid(ProcessesGrid, settings.ProcessesTable);
        LayoutPersistence.RestoreGrid(ServicesGrid, settings.ServicesTable);
        LayoutPersistence.RestoreGrid(NetworkingGrid, settings.NetworkTable);
    }

    private void CaptureTables()
    {
        if (_resetting || ViewModel is not { } vm) return;
        var settings = vm.Settings;
        LayoutPersistence.CaptureGrid(ApplicationsGrid, settings.ApplicationsTable, true);
        LayoutPersistence.CaptureGrid(ServicesGrid, settings.ServicesTable, true);
        LayoutPersistence.CaptureGrid(ProcessesGrid, settings.ProcessesTable);
        LayoutPersistence.CaptureGrid(NetworkingGrid, settings.NetworkTable);
        SyncColumnOrder(ProcessesGrid, settings.VisibleProcessColumns);
        SyncColumnOrder(NetworkingGrid, settings.VisibleNetworkColumns);
        vm.ScheduleSave();
    }

    private void ResetLayout()
    {
        if (ViewModel is not { } vm) return;
        _resetting = true;
        _openResMon?.Close();
        vm.Settings.ResourceTable = new();
        vm.Settings.ResourceMonitor = new() { WindowWidth = 740, WindowHeight = 520 };
        LayoutPersistence.RestoreWindow(this, vm.Settings);
        foreach (var grid in new[] { ApplicationsGrid, ServicesGrid, ProcessesGrid, NetworkingGrid })
        {
            grid.CollectionView?.SortDescriptions.Clear();
            for (int i = 0; i < grid.Columns.Count; i++)
            {
                var column = grid.Columns[i];
                if (_initialWidths.TryGetValue(column, out var width))
                {
                    column.Width = width;
                    column.DisplayIndex = i;
                }
            }
        }
        ProcessesGrid.Columns.Clear();
        NetworkingGrid.Columns.Clear();
        _resetting = false;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        tableScrollStabilizer.Dispose();
        ViewModel?.SetTableScrollInteraction(false);
        CaptureTables();
        _openResMon?.SaveLayout();
        ViewModel?.SaveSettings();
    }

    public void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void MinimizeWindow() => WindowState = WindowState.Minimized;

    private void ConfigureServiceSorting()
    {
        Comparison<ServiceRowViewModel>[] comparers =
        [
            (a, b) => CompareText(a.Name, b.Name),
            CompareServicePid,
            (a, b) => CompareText(a.Description, b.Description),
            (a, b) => CompareText(a.StatusText, b.StatusText),
            (a, b) => CompareText(a.Group, b.Group)
        ];

        for (int i = 0; i < comparers.Length; i++)
        {
            var compare = comparers[i];
            var column = ServicesGrid.Columns[i];
            column.CanUserSort = true;
            column.CustomSortComparer = Comparer<ServiceRowViewModel>.Create((a, b) =>
            {
                if (ReferenceEquals(a, b)) return 0;
                if (a is null) return -1;
                if (b is null) return 1;
                int order = compare(a, b);
                return order != 0 ? order : CompareText(a.Name, b.Name);
            });
        }
    }

    private int CompareServicePid(ServiceRowViewModel a, ServiceRowViewModel b)
    {
        if (a.Pid.HasValue == b.Pid.HasValue)
            return Nullable.Compare(a.Pid, b.Pid);

        // DataGrid reverses the comparator for descending order. Keep blank PIDs at the bottom.
        int missingOrder = a.Pid.HasValue ? -1 : 1;
        var comparer = ServicesGrid.Columns[1].CustomSortComparer;
        var sort = ServicesGrid.CollectionView?.SortDescriptions.OfType<DataGridComparerSortDescription>()
            .FirstOrDefault(description => ReferenceEquals(description.SourceComparer, comparer));
        return sort?.Direction == ListSortDirection.Descending ? -missingOrder : missingOrder;
    }

    private static int CompareText(string a, string b) =>
        StringComparer.CurrentCultureIgnoreCase.Compare(a, b);

    private void RefreshServiceSort()
    {
        if (ServicesGrid.CollectionView is { SortDescriptions.Count: > 0 } view)
            view.Refresh();
    }

    private void RefreshProcessMetricSort()
    {
        if (ProcessesGrid.CollectionView is not { SortDescriptions.Count: > 0 } view)
            return;

        foreach (var sort in view.SortDescriptions.OfType<DataGridComparerSortDescription>())
        {
            if (ProcessesGrid.Columns.Any(column => column.Tag is ProcessColumnId.NetworkSend or ProcessColumnId.NetworkReceive
                or ProcessColumnId.CpuUsage or ProcessColumnId.GpuUsage
                && ReferenceEquals(column.CustomSortComparer, sort.SourceComparer)))
            {
                view.Refresh();
                return;
            }
        }
    }

    public void RebuildProcessColumns()
    {
        if (ViewModel?.Settings is not { } settings) return;
        var layout = settings.ProcessesTable;
        if (!_resetting && ProcessesGrid.Columns.Count > 0)
            LayoutPersistence.CaptureGrid(ProcessesGrid, layout);
        BuildDynamicColumns(ProcessesGrid, CoreColumns.ProcessColumns, settings.VisibleProcessColumns, ProcessTooltip);
        if (IsVisible && !_resetting) LayoutPersistence.RestoreGrid(ProcessesGrid, layout);
    }

    private static string ProcessTooltip(ProcessColumnId column, ProcessSnapshot row)
    {
        if (column == ProcessColumnId.GpuUsage && row.GpuUsagePercent is null)
            return string.Format(Localizer.Instance["Proc_AcceleratorUnavailable"], "GPU");

        if ((column == ProcessColumnId.NetworkSend && row.NetworkSendBytesPerSecond is null)
            || (column == ProcessColumnId.NetworkReceive && row.NetworkReceiveBytesPerSecond is null))
        {
            return Localizer.Instance[row.NetworkState switch
            {
                ProcessNetworkState.AccessDenied => "Proc_NetworkAccessDenied",
                ProcessNetworkState.Unsupported => "Proc_NetworkUnsupported",
                _ => "Proc_NetworkWaiting"
            }];
        }

        return string.IsNullOrEmpty(row.HostedServicesSummary)
            ? $"{row.DisplayImageName} (PID {row.Pid})\n{row.ImagePathName}"
            : $"{row.DisplayImageName} (PID {row.Pid})\n{Localizer.Instance["Tab_Services"]}: {row.HostedServicesSummary}\n{row.CommandLine}";
    }

    public void RebuildNetworkColumns()
    {
        if (ViewModel?.Settings is not { } settings) return;
        var layout = settings.NetworkTable;
        if (!_resetting && NetworkingGrid.Columns.Count > 0)
            LayoutPersistence.CaptureGrid(NetworkingGrid, layout);
        BuildDynamicColumns(NetworkingGrid, CoreColumns.NetworkColumns, settings.VisibleNetworkColumns,
            (_, row) => $"{row.AdapterName} — {row.AdapterDescription}");
        if (IsVisible && !_resetting) LayoutPersistence.RestoreGrid(NetworkingGrid, layout);
    }

    private static void BuildDynamicColumns<TId, TRow>(
        DataGrid grid,
        IReadOnlyList<ColumnDescriptor<TId, TRow>> allDescriptors,
        List<TId>? visibleIds,
        Func<TId, TRow, string> tooltipBuilder)
        where TId : struct, Enum
        where TRow : class
    {
        grid.CollectionView?.SortDescriptions.Clear();
        grid.Columns.Clear();
        if (visibleIds is null) return;

        var loc = Localizer.Instance;
        var map = allDescriptors.ToDictionary(d => d.Id);

        foreach (var id in visibleIds)
        {
            if (!map.TryGetValue(id, out var desc)) continue;

            string title = loc[desc.TitleKey];
            var headerText = new FormattedText(title, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface(grid.FontFamily), grid.FontSize, Brushes.Black);
            var col = new DataGridTemplateColumn
            {
                Header = title,
                Tag = desc.Id,
                Width = new DataGridLength(Math.Max(desc.DefaultWidth, Math.Ceiling(headerText.Width) + 24)),
                MinWidth = 24,
                CanUserSort = true,
                CanUserReorder = !desc.IsPinned,
                CanUserResize = true,
                CustomSortComparer = new TypedRowComparer<TRow>(desc.SortKeySelector),
                CellTemplate = new FuncDataTemplate<TRow>((_, _) =>
                    new LiveMetricTextBlock<TRow>(desc.FormatValue, row => tooltipBuilder(id, row), desc.IsRightAligned))
            };

            grid.Columns.Add(col);
        }
    }

    private static void SyncColumnOrder<TId>(DataGrid grid, List<TId>? visibleIds) where TId : struct, Enum
    {
        if (visibleIds is null) return;
        var ordered = grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => c.Tag).OfType<TId>().ToArray();
        // Keep the preference for unavailable hardware without rendering its column.
        var present = ordered.ToHashSet();
        if (visibleIds.Count(present.Contains) != ordered.Length) return;
        int next = 0;
        for (int i = 0; i < visibleIds.Count; i++)
            if (present.Contains(visibleIds[i]))
                visibleIds[i] = ordered[next++];
    }

    private Task<bool> HandleConfirmAsync(string title, string body)
        => TaskManagerDialogs.ShowConfirmationAsync(this, title, body);

    private Task HandleMessageAsync(string title, string body)
        => TaskManagerDialogs.ShowMessageAsync(this, title, body);

    private Task HandleNewTaskAsync(bool _)
        => ViewModel is null ? Task.CompletedTask : TaskManagerDialogs.ShowNewTaskDialogAsync(this, ViewModel.Platform.Windows);

    private async Task HandleSelectColumnsAsync()
    {
        if (ViewModel is null) return;
        CaptureTables();
        bool changed = false;
        if (ViewModel.IsProcessesTab)
            changed = await TaskManagerDialogs.ShowSelectColumnsDialogAsync(this, CoreColumns.ProcessColumns, ViewModel.Settings.VisibleProcessColumns);
        else if (ViewModel.IsNetworkingTab)
            changed = await TaskManagerDialogs.ShowSelectColumnsDialogAsync(this, CoreColumns.NetworkColumns, ViewModel.Settings.VisibleNetworkColumns);

        if (changed)
            ViewModel.NotifyColumnsUpdated();
    }

    private Task HandleSetAffinityAsync(ProcessSnapshot proc)
        => ViewModel is null ? Task.CompletedTask : TaskManagerDialogs.ShowSetAffinityDialogAsync(this, proc, ViewModel.Platform.Processes);

    private Task HandleProcessPropertiesAsync(ProcessSnapshot proc)
        => TaskManagerDialogs.ShowProcessPropertiesDialogAsync(this, proc);

    private Task HandleSendMessageAsync(UserSessionInfo session)
        => ViewModel is null ? Task.CompletedTask : TaskManagerDialogs.ShowSendMessageDialogAsync(this, session, ViewModel.Platform.Users);

    private Task HandleResourceMonitorAsync()
    {
        if (ViewModel is null) return Task.CompletedTask;
        if (_openResMon is { IsVisible: true })
        {
            _openResMon.Activate();
            return Task.CompletedTask;
        }
        _openResMon = new ResourceMonitorWindow(ViewModel);
        _openResMon.Closed += (_, _) => _openResMon = null;
        _openResMon.Show(this);
        return Task.CompletedTask;
    }

    private Task HandleHelpOrAboutAsync(bool isAbout)
        => ViewModel is null ? Task.CompletedTask : TaskManagerDialogs.ShowHelpOrAboutAsync(this, isAbout, ViewModel.Platform.PlatformName);

    private sealed class TypedRowComparer<TRow>(Func<TRow, IComparable> selector) : IComparer where TRow : class
    {
        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is not TRow rx) return -1;
            if (y is not TRow ry) return 1;
            return selector(rx).CompareTo(selector(ry));
        }
    }
}
