using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using TaskManager.App.Controls;
using TaskManager.App.ViewModels;
using TaskManager.App.Views.Dialogs;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.App.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _subscribedVm;
    private ResourceMonitorWindow? _openResMon;

    public MainWindow()
    {
        InitializeComponent();
        WireStaticControlEvents();
    }

    public MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedVm is not null)
        {
            _subscribedVm.ProcessColumnsChanged -= RebuildProcessColumns;
            _subscribedVm.NetworkColumnsChanged -= RebuildNetworkColumns;
            _subscribedVm.UserColumnsChanged -= RebuildUserColumns;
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
            Width = _subscribedVm.Settings.WindowWidth;
            Height = _subscribedVm.Settings.WindowHeight;

            _subscribedVm.ProcessColumnsChanged += RebuildProcessColumns;
            _subscribedVm.NetworkColumnsChanged += RebuildNetworkColumns;
            _subscribedVm.UserColumnsChanged += RebuildUserColumns;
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

            RebuildProcessColumns();
            RebuildNetworkColumns();
            RebuildUserColumns();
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

        // Sync user drag-reordering of columns back to persistent settings (PDF p. 13)
        ProcessesGrid.ColumnReordered += (_, _) => SyncColumnOrder(ProcessesGrid, ViewModel?.Settings.VisibleProcessColumns);
        NetworkingGrid.ColumnReordered += (_, _) => SyncColumnOrder(NetworkingGrid, ViewModel?.Settings.VisibleNetworkColumns);
        UsersGrid.ColumnReordered += (_, _) => SyncColumnOrder(UsersGrid, ViewModel?.Settings.VisibleUserColumns);

        // Tiny Footprint Mode gesture: double-tap on outer border / oscilloscopes (PDF p. 5)
        AddHandler(DoubleTappedEvent, OnWindowDoubleTapped, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnWindowPointerPressedForDrag, RoutingStrategies.Tunnel);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsTinyFootprintMode) && ViewModel is not null)
        {
            ApplyTinyFootprintChrome(ViewModel.IsTinyFootprintMode);
        }
    }

    public void ApplyTinyFootprintChrome(bool tiny)
    {
        WindowDecorations = tiny ? WindowDecorations.BorderOnly : WindowDecorations.Full;
        MainTabs.Padding = tiny ? new Thickness(2) : new Thickness(8);
        MainTabs.Margin = tiny ? new Thickness(0) : new Thickness(6, 4, 6, 4);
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
                ViewModel.SelectedTabIndex = (ViewModel.SelectedTabIndex + 5) % 6;
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                ViewModel.SelectedTabIndex = (ViewModel.SelectedTabIndex + 1) % 6;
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
        else if ((change.Property == WidthProperty || change.Property == HeightProperty) &&
                 ViewModel is not null &&
                 WindowState == WindowState.Normal &&
                 !ViewModel.IsTinyFootprintMode)
        {
            ViewModel.Settings.WindowWidth = Width;
            ViewModel.Settings.WindowHeight = Height;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ViewModel?.SaveSettings();
        _openResMon?.Close();
        base.OnClosing(e);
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

    public void RebuildProcessColumns()
        => BuildDynamicColumns(ProcessesGrid, CoreColumns.ProcessColumns, ViewModel?.Settings.VisibleProcessColumns,
            row => string.IsNullOrEmpty(row.HostedServicesSummary)
                ? $"{row.DisplayImageName} (PID {row.Pid})\n{row.ImagePathName}"
                : $"{row.DisplayImageName} (PID {row.Pid})\nСлужбы: {row.HostedServicesSummary}\n{row.CommandLine}");

    public void RebuildNetworkColumns()
        => BuildDynamicColumns(NetworkingGrid, CoreColumns.NetworkColumns, ViewModel?.Settings.VisibleNetworkColumns,
            row => $"{row.AdapterName} — {row.AdapterDescription}");

    public void RebuildUserColumns()
        => BuildDynamicColumns(UsersGrid, CoreColumns.UserColumns, ViewModel?.Settings.VisibleUserColumns,
            row => $"{row.UserName} (Session {row.SessionId})");

    private static void BuildDynamicColumns<TId, TRow>(
        DataGrid grid,
        IReadOnlyList<ColumnDescriptor<TId, TRow>> allDescriptors,
        List<TId>? visibleIds,
        Func<TRow, string> tooltipBuilder)
        where TId : struct, Enum
        where TRow : class
    {
        grid.Columns.Clear();
        if (visibleIds is null) return;

        var loc = Localizer.Instance;
        var map = allDescriptors.ToDictionary(d => d.Id);

        foreach (var id in visibleIds)
        {
            if (!map.TryGetValue(id, out var desc)) continue;

            var col = new DataGridTemplateColumn
            {
                Header = loc[desc.TitleKey],
                Tag = desc.Id,
                Width = new DataGridLength(desc.DefaultWidth),
                CanUserSort = true,
                CanUserReorder = !desc.IsPinned,
                CanUserResize = true,
                CustomSortComparer = new TypedRowComparer<TRow>(desc.SortKeySelector),
                CellTemplate = new FuncDataTemplate<TRow>((row, _) =>
                {
                    if (row is null) return new TextBlock();
                    var tb = new TextBlock
                    {
                        Text = desc.FormatValue(row, loc),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = desc.IsRightAligned ? TextAlignment.Right : TextAlignment.Left,
                        HorizontalAlignment = desc.IsRightAligned ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(4, 0)
                    };
                    ToolTip.SetTip(tb, tooltipBuilder(row));
                    return tb;
                })
            };

            grid.Columns.Add(col);
        }
    }

    private static void SyncColumnOrder<TId>(DataGrid grid, List<TId>? visibleIds) where TId : struct, Enum
    {
        if (visibleIds is null) return;
        var ordered = grid.Columns
            .OrderBy(c => c.DisplayIndex)
            .Select(c => c.Tag)
            .OfType<TId>()
            .ToList();
        if (ordered.Count == visibleIds.Count)
        {
            visibleIds.Clear();
            visibleIds.AddRange(ordered);
        }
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
        bool changed = false;
        if (ViewModel.IsProcessesTab)
            changed = await TaskManagerDialogs.ShowSelectColumnsDialogAsync(this, CoreColumns.ProcessColumns, ViewModel.Settings.VisibleProcessColumns);
        else if (ViewModel.IsNetworkingTab)
            changed = await TaskManagerDialogs.ShowSelectColumnsDialogAsync(this, CoreColumns.NetworkColumns, ViewModel.Settings.VisibleNetworkColumns);
        else if (ViewModel.IsUsersTab)
            changed = await TaskManagerDialogs.ShowSelectColumnsDialogAsync(this, CoreColumns.UserColumns, ViewModel.Settings.VisibleUserColumns);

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
