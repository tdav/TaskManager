using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TaskManager.App.Controls;
using TaskManager.App.ViewModels;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.App.Views.Dialogs;

/// <summary>
/// Cross-platform Resource Monitor window featuring the interactive 5-segment Physical Memory
/// visualization from PDF p. 27 and per-process Disk I/O breakdown (PDF pp. 29-30, 38).
/// </summary>
public sealed class ResourceMonitorWindow : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly MemorySegmentsBarControl _segmentsControl;
    private readonly DataGrid _ioGrid;

    public ResourceMonitorWindow(MainWindowViewModel vm)
    {
        _vm = vm;
        var loc = Localizer.Instance;
        bool ru = loc.Language == AppLanguage.Russian;

        Title = loc["ResMon_Title"];
        Width = 740;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(240, 240, 240));

        _segmentsControl = new MemorySegmentsBarControl();

        _ioGrid = new DataGrid
        {
            IsReadOnly = true,
            AutoGenerateColumns = false
        };
        _ioGrid.Classes.Add("win7grid");
        BuildIoColumns(ru);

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

    protected override void OnClosed(EventArgs e)
    {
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

        var topIo = snap.Processes
            .Where(x => !x.IsSystemIdle)
            .OrderByDescending(x => x.IoDiskBytesPerSec)
            .ThenByDescending(x => x.IoReadBytes + x.IoWriteBytes)
            .Take(60)
            .ToList();
        _ioGrid.ItemsSource = topIo;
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
    }

    private static DataGridTemplateColumn MakeCol(string header, double width, bool rightAlign, Func<ProcessSnapshot, string> fmt)
        => new()
        {
            Header = header,
            Width = new DataGridLength(width),
            CellTemplate = new FuncDataTemplate<ProcessSnapshot>((row, _) => new TextBlock
            {
                Text = row is null ? string.Empty : fmt(row),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = rightAlign ? TextAlignment.Right : TextAlignment.Left,
                Margin = new Thickness(4, 0)
            })
        };
}
