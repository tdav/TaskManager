using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TaskManager.Controls;
using TaskManager.ViewModels;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.Views.Dialogs;

/// <summary>
/// Cross-platform Resource Monitor window featuring the interactive 5-segment Physical Memory
/// visualization from PDF p. 27 and per-process Disk I/O breakdown (PDF pp. 29-30, 38).
/// </summary>
public sealed class ResourceMonitorWindow : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly MemorySegmentsBarControl _segmentsControl;
    private readonly DataGrid _ioGrid;
    private readonly ObservableCollection<ProcessSnapshot> ioRows = [];
    private readonly Dictionary<int, ProcessSnapshot> ioRowsByPid = [];
    private readonly DataGridScrollStabilizer scrollStabilizer;
    private bool isIoScrollPaused;
    private MonitoringTickSnapshot? deferredIoSnapshot;

    public ResourceMonitorWindow(MainWindowViewModel vm)
    {
        _vm = vm;
        var loc = Localizer.Instance;
        bool ru = loc.Language == AppLanguage.Russian;

        Title = loc["ResMon_Title"];
        Width = 740;
        Height = 520;
        MinWidth = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _segmentsControl = new MemorySegmentsBarControl();

        _ioGrid = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = false,
            ItemsSource = this.ioRows
        };
        _ioGrid.Classes.Add("win7grid");
        BuildIoColumns(ru);
        LayoutPersistence.RestoreWindow(this, vm.Settings.ResourceMonitor);
        LayoutPersistence.TrackWindow(this, () => vm.Settings.ResourceMonitor, vm.ScheduleSave);
        LayoutPersistence.TrackGrid(_ioGrid, SaveLayout);
        Opened += (_, _) =>
        {
            LayoutPersistence.RestoreGrid(_ioGrid, vm.Settings.ResourceTable);
            vm.Settings.ResourceMonitorOpen = true;
            vm.ScheduleSave();
        };

        this.scrollStabilizer = new DataGridScrollStabilizer(active =>
        {
            this.isIoScrollPaused = active;
            if (!active && this.deferredIoSnapshot is not null)
            {
                var pending = this.deferredIoSnapshot;
                this.deferredIoSnapshot = null;
                SyncIoTable(pending);
            }
        });
        this.scrollStabilizer.Attach(_ioGrid);

        var bottomBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0)
        };
        DockPanel.SetDock(bottomBar, Dock.Bottom);

        if (OperatingSystem.IsWindows())
        {
            var nativeBtn = new Button { Content = ru ? "Открыть системный resmon.exe..." : "Launch native resmon.exe..." };
            nativeBtn.Classes.Add("win7btn");
            nativeBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true }); }
                catch { }
            };
            bottomBar.Children.Add(nativeBtn);
        }

        var closeBtn = new Button { Content = loc["Dlg_OK"], IsDefault = true };
        closeBtn.Classes.Add("win7btn");
        closeBtn.Click += (_, _) => Close();
        bottomBar.Children.Add(closeBtn);

        var memGroup = new Border
        {
            Margin = new Thickness(0, 0, 0, 10),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = ru
                            ? "Физическая память: как 4 счётчика Диспетчера задач Windows 7 накладываются на 5 сегментов ОЗУ"
                            : "Physical Memory: 4 Windows 7 Task Manager counters mapped onto 5 physical RAM segments",
                        FontWeight = FontWeight.SemiBold
                    },
                    _segmentsControl
                }
            }
        };
        memGroup.Classes.Add("win7group");
        DockPanel.SetDock(memGroup, Dock.Top);

        var ioHeader = new TextBlock
        {
            Text = ru
                ? "Активность ввода-вывода (Диск и I/O по процессам)"
                : "Disk & I/O Activity by Process",
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2, 0, 0, 4)
        };
        DockPanel.SetDock(ioHeader, Dock.Top);

        Content = new DockPanel
        {
            Margin = new Thickness(12),
            Children =
            {
                bottomBar,
                memGroup,
                ioHeader,
                _ioGrid
            }
        };

        _vm.TickUpdated += OnTickUpdated;
        if (_vm.LatestSnapshot is not null)
            OnTickUpdated(_vm.LatestSnapshot);
    }

    internal void SaveLayout()
    {
        LayoutPersistence.CaptureGrid(_ioGrid, _vm.Settings.ResourceTable, true);
        _vm.ScheduleSave();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        SaveLayout();
        if (e.CloseReason == WindowCloseReason.WindowClosing)
            _vm.Settings.ResourceMonitorOpen = false;
        _vm.SaveSettings();
    }

    protected override void OnClosed(EventArgs e)
    {
        this.scrollStabilizer.Dispose();
        _vm.TickUpdated -= OnTickUpdated;
        base.OnClosed(e);
    }

    private void OnTickUpdated(MonitoringTickSnapshot snap)
    {
        var p = snap.Performance;
        _segmentsControl.InUseMb = p.InUseMb;
        _segmentsControl.ModifiedMb = p.ModifiedMb;
        _segmentsControl.StandbyMb = p.StandbyMb;
        _segmentsControl.FreeMb = p.FreeMb;
        _segmentsControl.HardwareReservedMb = p.HardwareReservedMb;

        if (this.isIoScrollPaused)
        {
            this.deferredIoSnapshot = snap;
            return;
        }

        SyncIoTable(snap);
    }

    private void SyncIoTable(MonitoringTickSnapshot snap)
    {
        int? prevPid = (_ioGrid.SelectedItem as ProcessSnapshot)?.Pid;
        this.scrollStabilizer.CaptureOffsets();
        try
        {
            var topIo = snap.Processes
                .Where(x => !x.IsSystemIdle)
                .OrderByDescending(x => x.IoDiskBytesPerSec)
                .ThenByDescending(x => x.IoReadBytes + x.IoWriteBytes)
                .Take(60)
                .ToList();

            var activePids = new HashSet<int>(topIo.Count);
            for (int i = 0; i < topIo.Count; i++)
                activePids.Add(topIo[i].Pid);

            for (int i = this.ioRows.Count - 1; i >= 0; i--)
            {
                int pid = this.ioRows[i].Pid;
                if (!activePids.Contains(pid))
                {
                    this.ioRows.RemoveAt(i);
                    this.ioRowsByPid.Remove(pid);
                }
            }

            for (int targetIdx = 0; targetIdx < topIo.Count; targetIdx++)
            {
                var fresh = topIo[targetIdx];
                if (this.ioRowsByPid.TryGetValue(fresh.Pid, out var existing))
                {
                    existing.UpdateFrom(fresh);
                    if (targetIdx < this.ioRows.Count && this.ioRows[targetIdx].Pid != fresh.Pid)
                    {
                        int curIdx = -1;
                        for (int k = targetIdx + 1; k < this.ioRows.Count; k++)
                        {
                            if (this.ioRows[k].Pid == fresh.Pid)
                            {
                                curIdx = k;
                                break;
                            }
                        }
                        if (curIdx > targetIdx)
                            this.ioRows.Move(curIdx, targetIdx);
                    }
                }
                else
                {
                    var created = fresh.Clone();
                    this.ioRowsByPid[fresh.Pid] = created;
                    this.ioRows.Insert(Math.Min(targetIdx, this.ioRows.Count), created);
                }
            }

            if (_ioGrid.CollectionView is { SortDescriptions.Count: > 0 } view)
                view.Refresh();

            if (prevPid.HasValue && this.ioRowsByPid.TryGetValue(prevPid.Value, out var restored))
            {
                if (!ReferenceEquals(_ioGrid.SelectedItem, restored))
                    _ioGrid.SelectedItem = restored;
            }
        }
        finally
        {
            this.scrollStabilizer.RestoreOffsets();
        }
    }

    private void BuildIoColumns(bool ru)
    {
        var loc = Localizer.Instance;
        _ioGrid.Columns.Add(MakeCol(loc["PCol_1"], 165, false, p => p.DisplayImageName));
        _ioGrid.Columns.Add(MakeCol("PID", 75, true, p => p.Pid.ToString()));
        _ioGrid.Columns.Add(MakeCol(ru ? "Скорость I/O (Б/с)" : "I/O Rate (B/s)", 155, true, p => CoreColumns.FormatCount(p.IoDiskBytesPerSec)));
        _ioGrid.Columns.Add(MakeCol(loc["PCol_24"], 160, true, p => CoreColumns.FormatBytesCount(p.IoReadBytes, loc)));
        _ioGrid.Columns.Add(MakeCol(loc["PCol_25"], 160, true, p => CoreColumns.FormatBytesCount(p.IoWriteBytes, loc)));
        _ioGrid.Columns.Add(MakeCol(loc["Tab_Services"], 160, false, p => p.HostedServicesSummary));
        (string Id, Func<ProcessSnapshot, IComparable> Key)[] keys =
        [
            ("Image", p => p.DisplayImageName), ("Pid", p => p.Pid), ("Rate", p => p.IoDiskBytesPerSec),
            ("Read", p => p.IoReadBytes), ("Write", p => p.IoWriteBytes), ("Services", p => p.HostedServicesSummary)
        ];
        for (int i = 0; i < keys.Length; i++)
        {
            var (id, key) = keys[i];
            _ioGrid.Columns[i].Tag = id;
            _ioGrid.Columns[i].CustomSortComparer = Comparer<ProcessSnapshot>.Create((a, b) => key(a).CompareTo(key(b)));
        }
    }

    private static DataGridTemplateColumn MakeCol(string header, double width, bool rightAlign, Func<ProcessSnapshot, string> fmt)
        => new()
        {
            Header = header,
            Width = new DataGridLength(width),
            CellTemplate = new FuncDataTemplate<ProcessSnapshot>((_, _) =>
                new LiveMetricTextBlock<ProcessSnapshot>((row, _) => fmt(row), null, rightAlign))
        };
}
