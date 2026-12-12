using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TaskManager.Services;
using TaskManager.ViewModels;
using TaskManager.Views;
using TaskManager.Views.Dialogs;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using Xunit;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.Tests;

public sealed class MainWindowHeadlessUiTests
{
    [AvaloniaFact]
    public void PerformanceCharts_ShareHeightAfterResizeAndInTinyMode()
    {
        foreach (bool hasNpu in new[] { true, false })
        {
            var file = Path.Combine(Path.GetTempPath(), $"tm_rows_{Guid.NewGuid():N}.json");
            using var engine = new MonitoringEngine(new FakePlatformMonitorSuite
            {
                Accelerators = new FakeAccelerators { DeviceName = hasNpu ? "Test NPU" : null }
            });
            try
            {
                var settings = new TaskManagerSettings { LastSelectedTabIndex = 3 };
                using var vm = new MainWindowViewModel(engine, new SettingsService(file), settings, startTimer: false);
                var window = new MainWindow { DataContext = vm };
                window.Show();
                try
                {
                    vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
                    var charts = window.FindControl<UniformGrid>("PerformanceCharts")!;
                    foreach (var (width, height, tiny) in new[] { (760, 600, false), (520, 400, false),
                                 (1177, 873, false), (811, 535, true), (320, 240, true), (960, 702, false) })
                    {
                        if (tiny != vm.IsTinyFootprintMode) vm.ToggleTinyFootprint();
                        window.Width = width;
                        window.Height = height;
                        Dispatcher.UIThread.RunJobs();
                        window.UpdateLayout();

                        var rows = charts.Children.Where(c => c.IsVisible).ToArray();
                        Assert.Equal(3, rows.Length);
                        var gpu = window.FindControl<Grid>("GpuPanel")!;
                        var npu = window.FindControl<Grid>("NpuPanel")!;
                        Assert.True(gpu.IsVisible);
                        Assert.Equal("36%", vm.GpuMeterText);
                        Assert.Equal(gpu.Bounds.Width < 352, gpu.Classes.Contains("compact"));
                        Assert.Equal(gpu.Bounds.Width < 208, gpu.Classes.Contains("tiny"));
                        Assert.Equal(hasNpu, npu.IsVisible);
                        Assert.Equal(rows[1].Bounds.Height, gpu.Bounds.Height);
                        if (hasNpu)
                        {
                            Assert.Equal(gpu.Bounds.Width, npu.Bounds.Width);
                            Assert.Equal(gpu.Bounds.Height, npu.Bounds.Height);
                            Assert.Equal(6, npu.Bounds.Left - gpu.Bounds.Right, 1);
                            Assert.Equal("12.5%", vm.NpuMeterText.Replace(',', '.'));
                        }
                        else
                        {
                            Assert.Equal(rows[1].Bounds.Width, gpu.Bounds.Width);
                        }
                        Assert.True(rows[0].Bounds.Height >= 94);
                        Assert.All(rows, row => Assert.Equal(rows[0].Bounds.Height, row.Bounds.Height));
                        Assert.InRange(Math.Abs(rows[^1].Bounds.Bottom - charts.Bounds.Height), 0, 1);
                    }
                }
                finally { window.Close(); }
            }
            finally { File.Delete(file); }
        }
    }

    [AvaloniaFact]
    public async Task Layout_MissingNpuAndMonitor_HandlesDefaultsAndCompactMode()
    {
        var file = Path.Combine(Path.GetTempPath(), $"tm_layout_{Guid.NewGuid():N}.json");
        var service = new SettingsService(file);
        using var engine = new MonitoringEngine(new FakePlatformMonitorSuite());
        var settings = service.Load();
        settings.LastSelectedTabIndex = 1;
        settings.WindowX = -50000;
        settings.WindowY = -50000;
        settings.VisibleProcessColumns.Reverse();
        try
        {
            using var vm = new MainWindowViewModel(engine, service, settings, startTimer: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var grid = window.FindControl<DataGrid>("ProcessesGrid")!;
            Assert.DoesNotContain(grid.Columns, c => c.Tag is ProcessColumnId.NpuUsage);
            Assert.False(window.FindControl<Grid>("NpuPanel")!.IsVisible);
            Assert.NotNull(window.Screens.ScreenFromPoint(window.Position));
            var dialog = vm.OpenSelectColumnsAsync();
            Dispatcher.UIThread.RunJobs();
            var selector = Assert.Single(window.OwnedWindows);
            var boxes = selector.GetVisualDescendants().OfType<CheckBox>().ToList();
            Assert.DoesNotContain(boxes, b => b.Content?.ToString() == "NPU");
            Assert.Contains(boxes, b => b.Content?.ToString() == "GPU");
            var buttons = selector.GetVisualDescendants().OfType<Button>().ToList();
            buttons.Single(b => b.Content?.ToString() == "По умолчанию")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            buttons.Single(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await dialog;
            Assert.Equal(TaskManagerSettings.CreateDefaultProcessColumns(),
                grid.Columns.Select(c => (ProcessColumnId)c.Tag!));
            vm.ToggleTinyFootprint();
            window.Close();
            var reloaded = service.Load();
            Assert.True(reloaded.TinyFootprint);
            using var vm2 = new MainWindowViewModel(engine, service, reloaded, startTimer: false);
            var restored = new MainWindow { DataContext = vm2 };
            restored.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Avalonia.Controls.WindowDecorations.BorderOnly, restored.WindowDecorations);
            restored.Close();
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public async Task NpuMonitoring_RequiresExplicitOptIn_AndSurvivesUnavailableCounters()
    {
        var file = Path.Combine(Path.GetTempPath(), $"tm_npu_{Guid.NewGuid():N}.json");
        var service = new SettingsService(file);
        var npu = new FakeAccelerators { Activity = null };
        using var engine = new MonitoringEngine(new FakePlatformMonitorSuite { Accelerators = npu });
        try
        {
            using var vm = new MainWindowViewModel(engine, service, service.Load(), startTimer: false);
            bool approve = false;
            vm.RequestConfirmationAsync += (_, _) => Task.FromResult(approve);
            await vm.ToggleNpuMonitoringCommand.ExecuteAsync(null);
            Assert.False(npu.Configured);
            Assert.False(vm.ExtendedNpuMonitoring);
            approve = true;
            await vm.ToggleNpuMonitoringCommand.ExecuteAsync(null);
            Assert.True(npu.Configured);
            Assert.True(service.Load().ExtendedNpuMonitoring);
            Assert.Equal("—", vm.NpuMeterText);
            npu.Activity = 0;
            await vm.ToggleNpuMonitoringCommand.ExecuteAsync(null);
            Assert.False(npu.Configured);
            Assert.False(service.Load().ExtendedNpuMonitoring);
            Assert.Equal("0%", vm.NpuMeterText);
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public async Task Layout_RestoresAcrossRestartAndLanguageChange()
    {
        var file = Path.Combine(Path.GetTempPath(), $"tm_layout_{Guid.NewGuid():N}.json");
        var service = new SettingsService(file);
        using var engine = new MonitoringEngine(new FakePlatformMonitorSuite { Accelerators = new FakeAccelerators() });
        try
        {
            using (var vm = new MainWindowViewModel(engine, service, service.Load(), startTimer: false))
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                vm.SelectedTabIndex = 1;
                vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
                Dispatcher.UIThread.RunJobs();
                var grid = window.FindControl<DataGrid>("ProcessesGrid")!;
                Assert.DoesNotContain(grid.Columns, c => c.Tag is ProcessColumnId.NpuUsage);
                Assert.Equal(["CPU", "GPU"], grid.Columns.Skip(1).Take(2).Select(c => c.Header?.ToString()));
                Assert.True(window.FindControl<Grid>("NpuPanel")!.IsVisible);
                Assert.Contains("Test NPU", vm.NpuDetails);
                Assert.Contains("1100 МГц", vm.NpuDetails);
                Assert.EndsWith("%", vm.NpuMeterText);
                var gpu = grid.Columns[2];
                gpu.Width = new DataGridLength(119);
                gpu.Sort(System.ComponentModel.ListSortDirection.Descending);
                Dispatcher.UIThread.RunJobs();
                vm.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains("1100 MHz", vm.NpuDetails);
                Assert.Equal(119, grid.Columns[2].Width.Value);
                grid.Columns[2].DisplayIndex = 1;
                window.FindControl<DataGrid>("ServicesGrid")!.Columns[3].DisplayIndex = 0;
                window.FindControl<DataGrid>("NetworkingGrid")!.Columns[1].Width = new DataGridLength(212);
                window.FindControl<DataGrid>("ApplicationsGrid")!.Columns[1].Width = new DataGridLength(168);
                window.Width = 840;
                window.Height = 472;
                window.Position = new Avalonia.PixelPoint(53, 36);
                await vm.OpenResourceMonitorAsync();
                var monitor = Assert.Single(window.OwnedWindows.OfType<ResourceMonitorWindow>());
                monitor.Width = 771;
                monitor.GetVisualDescendants().OfType<DataGrid>().Single().Columns[1].DisplayIndex = 0;
                Dispatcher.UIThread.RunJobs();
                window.Close();
            }
            var saved = service.Load();
            Assert.True(saved.ResourceMonitorOpen);
            Assert.Equal("GpuUsage", saved.ProcessesTable.SortColumn);
            Assert.True(saved.ProcessesTable.Descending);
            using var second = new MainWindowViewModel(engine, service, saved, startTimer: false);
            var restored = new MainWindow { DataContext = second };
            restored.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.Equal(1, second.SelectedTabIndex);
                Assert.Equal(840, restored.Width);
                Assert.Equal(472, restored.Height);
                Assert.Equal(new Avalonia.PixelPoint(53, 36), restored.Position);
                var grid = restored.FindControl<DataGrid>("ProcessesGrid")!;
                Assert.Equal(ProcessColumnId.GpuUsage, grid.Columns[1].Tag);
                Assert.Equal(119, grid.Columns[1].Width.Value);
                Assert.Equal(System.ComponentModel.ListSortDirection.Descending,
                    Assert.Single(grid.CollectionView!.SortDescriptions).Direction);
                Assert.Equal(0, restored.FindControl<DataGrid>("ServicesGrid")!.Columns[3].DisplayIndex);
                Assert.Equal(212, restored.FindControl<DataGrid>("NetworkingGrid")!.Columns[1].Width.Value);
                Assert.Equal(168, restored.FindControl<DataGrid>("ApplicationsGrid")!.Columns[1].Width.Value);
                var monitor = Assert.Single(restored.OwnedWindows.OfType<ResourceMonitorWindow>());
                Assert.Equal(771, monitor.Width);
                Assert.Equal(0, monitor.GetVisualDescendants().OfType<DataGrid>().Single().Columns[1].DisplayIndex);
                monitor.Close();
                Assert.False(saved.ResourceMonitorOpen);
            }
            finally { restored.Close(); }
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public void ApplicationsTab_HidesWhenEmptyOnMacAndRestoresWhenWindowsAppear()
    {
        var platform = new FakePlatformMonitorSuite { ShowEmptyApplicationsTab = false, HasApplicationWindows = false };
        var engine = new MonitoringEngine(platform);
        var configPath = Path.Combine(Path.GetTempPath(), $"tm_ui_{Guid.NewGuid():N}.json");
        using var vm = new MainWindowViewModel(engine, new SettingsService(configPath), new TaskManagerSettings(), startTimer: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            var tabs = window.FindControl<TabControl>("MainTabs")!;
            var applications = Assert.IsType<TabItem>(tabs.Items[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.False(applications.IsVisible);
            Assert.Equal(1, tabs.SelectedIndex);
            vm.CycleTab(-1);
            Assert.Equal(4, tabs.SelectedIndex);
            vm.CycleTab(1);
            Assert.Equal(1, tabs.SelectedIndex);

            platform.HasApplicationWindows = true;
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(applications.IsVisible);

            vm.SelectedTabIndex = 0;
            platform.HasApplicationWindows = false;
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
            Dispatcher.UIThread.RunJobs();
            Assert.False(applications.IsVisible);
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.False(window.FindControl<MenuItem>("WindowsTopMenu")!.IsVisible);
        }
        finally
        {
            window.Close();
            File.Delete(configPath);
        }
    }

    [AvaloniaFact]
    public void ServicesTable_SortsNumericPidAndKeepsSelectionOnRefresh()
    {
        var platform = new FakePlatformMonitorSuite
        {
            ServiceSamples =
            [
                new("one", 10, "X", ServiceRunStatus.Running, "Z"),
                new("two", 2, "Y", ServiceRunStatus.Running, "Z"),
                new("three", 100, "W", ServiceRunStatus.Running, "Z"),
                new("missing", null, "Z", ServiceRunStatus.Stopped, "Y")
            ]
        };
        using var engine = new MonitoringEngine(platform);
        var configPath = Path.Combine(Path.GetTempPath(), $"tm_ui_{Guid.NewGuid():N}.json");
        using var vm = new MainWindowViewModel(engine, new SettingsService(configPath),
            new TaskManagerSettings { LastSelectedTabIndex = 2, WindowWidth = 520, WindowHeight = 410 }, startTimer: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
            Assert.Equal(410, window.Height);
            var grid = window.FindControl<DataGrid>("ServicesGrid")!;
            Assert.All(grid.Columns, column => Assert.NotNull(column.CustomSortComparer));
            var pidColumn = grid.Columns[1];
            pidColumn.Sort(System.ComponentModel.ListSortDirection.Ascending);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([2, 10, 100, null], grid.CollectionView.Cast<ServiceRowViewModel>().Select(row => row.Pid));

            pidColumn.Sort(System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([100, 10, 2, null], grid.CollectionView.Cast<ServiceRowViewModel>().Select(row => row.Pid));

            vm.SelectedService = vm.Services.Single(row => row.Name == "two");
            var selected = vm.SelectedService;
            platform.ServiceSamples = platform.ServiceSamples.Select(service => service.Name == "two"
                ? service with { Pid = 101 } : service).ToArray();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, false), true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([101, 100, 10, null], grid.CollectionView.Cast<ServiceRowViewModel>().Select(row => row.Pid));
            Assert.Same(selected, vm.SelectedService);
        }
        finally
        {
            window.Close();
            File.Delete(configPath);
        }
    }

    [AvaloniaFact]
    public void ProcessesTable_ResortsWhenNetworkRatesChange()
    {
        var platform = new TreeFakePlatformMonitorSuite();
        using var engine = new MonitoringEngine(platform);
        var configPath = Path.Combine(Path.GetTempPath(), $"tm_ui_{Guid.NewGuid():N}.json");
        using var vm = new MainWindowViewModel(engine, new SettingsService(configPath),
            new TaskManagerSettings { LastSelectedTabIndex = 1 }, startTimer: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            void ApplyRates(long first, long second)
            {
                var snap = engine.Poll(true, false, false, false);
                snap.Processes.Single(row => row.Pid == 1000).NetworkSendBytesPerSecond = first;
                snap.Processes.Single(row => row.Pid == 2000).NetworkSendBytesPerSecond = second;
                vm.ApplySnapshotOnUiThread(snap, true);
                Dispatcher.UIThread.RunJobs();
            }

            ApplyRates(2000, 100);
            var grid = window.FindControl<DataGrid>("ProcessesGrid")!;
            grid.Columns.Single(c => c.Tag is ProcessColumnId.NetworkSend).Sort(System.ComponentModel.ListSortDirection.Descending);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1000, grid.CollectionView.Cast<ProcessSnapshot>().First().Pid);
            vm.SelectedProcess = vm.FilteredProcesses.Single(row => row.Pid == 1000);

            ApplyRates(100, 3000);
            Assert.Equal(2000, grid.CollectionView.Cast<ProcessSnapshot>().First().Pid);
            Assert.Equal(1000, vm.SelectedProcess?.Pid);
        }
        finally
        {
            window.Close();
            File.Delete(configPath);
        }
    }

    [AvaloniaFact]
    public void NetworkingTable_FiltersByConnectionStatusAndKeepsIdleAdapters()
    {
        var connected = new NetworkAdapterRawSample { AdapterId = "wifi", AdapterName = "Wi-Fi", IsOperational = true };
        var disconnected = new NetworkAdapterRawSample { AdapterId = "ethernet", AdapterName = "Ethernet" };
        var platform = new FakePlatformMonitorSuite { NetworkSamples = [disconnected, connected] };
        var engine = new MonitoringEngine(platform);
        var configPath = Path.Combine(Path.GetTempPath(), $"tm_ui_{Guid.NewGuid():N}.json");
        using var vm = new MainWindowViewModel(engine, new SettingsService(configPath), new TaskManagerSettings { LastSelectedTabIndex = 4 }, startTimer: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        try
        {
            var grid = window.FindControl<DataGrid>("NetworkingGrid")!;
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, true), true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("wifi", Assert.Single(grid.ItemsSource!.Cast<NetworkAdapterSnapshot>()).AdapterId);

            platform.NetworkSamples =
            [
                new NetworkAdapterRawSample { AdapterId = "wifi", AdapterName = "Wi-Fi" },
                new NetworkAdapterRawSample { AdapterId = "ethernet", AdapterName = "Ethernet", IsOperational = true }
            ];
            vm.ApplySnapshotOnUiThread(engine.Poll(true, false, false, true), true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ethernet", Assert.Single(grid.ItemsSource!.Cast<NetworkAdapterSnapshot>()).AdapterId);
        }
        finally
        {
            window.Close();
            File.Delete(configPath);
        }
    }

    [AvaloniaFact]
    public void MainWindow_ContextMenus_DynamicColumns_CtrlFreeze_TinyFootprint_AndAppIcon()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_ui_{Guid.NewGuid():N}.json");
        try
        {
            var fake = new FakePlatformMonitorSuite();
            var engine = new MonitoringEngine(fake);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();

            // Initial poll
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false), true);
            Dispatcher.UIThread.RunJobs();

            // 1. Context-sensitive "Windows" top menu visible ONLY on Applications tab (tab 0)
            var winMenu = window.FindControl<MenuItem>("WindowsTopMenu")!;
            vm.SelectedTabIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.True(winMenu.IsVisible);

            for (int tab = 1; tab <= 4; tab++)
            {
                vm.SelectedTabIndex = tab;
                Dispatcher.UIThread.RunJobs();
                Assert.False(winMenu.IsVisible);
            }

            // 2. Enable all available Process columns & all 26 Networking columns dynamically
            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;
            Assert.Equal(9, procGrid.Columns.Count);
            Assert.Equal(14, procGrid.FontSize);
            Assert.True(procGrid.RowHeight >= 24);
            Assert.True(procGrid.ColumnHeaderHeight >= 27);
            Assert.Contains(procGrid.Columns, c => c.Tag is ProcessColumnId id && id == ProcessColumnId.CommandLine);
            settings.VisibleProcessColumns = CoreColumns.ProcessColumns.Select(c => c.Id).ToList();
            window.RebuildProcessColumns();
            Assert.Equal(34, procGrid.Columns.Count);

            var netGrid = window.FindControl<DataGrid>("NetworkingGrid")!;
            Assert.Equal(4, netGrid.Columns.Count);
            settings.VisibleNetworkColumns = CoreColumns.NetworkColumns.Select(c => c.Id).ToList();
            window.RebuildNetworkColumns();
            Assert.Equal(26, netGrid.Columns.Count);

            // 3. Hold Ctrl -> freezes process list while Performance counters advance
            vm.IsCtrlFreezeActive = true;
            long wsBefore = vm.FilteredProcesses.First(p => p.Pid == 4200).WorkingSetBytes;
            fake.AdvanceTick();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false));
            Assert.Equal(wsBefore, vm.FilteredProcesses.First(p => p.Pid == 4200).WorkingSetBytes);
            Assert.Contains("Ctrl", vm.StatusProcessesText);

            // Release Ctrl -> immediately unfreezes to latest snapshot
            vm.IsCtrlFreezeActive = false;
            Assert.True(vm.FilteredProcesses.First(p => p.Pid == 4200).WorkingSetBytes > wsBefore);

            // 4. Tiny Footprint Mode toggles WindowDecorations and hides Menu & StatusBar
            var topMenu = window.FindControl<Menu>("TopMenuBar")!;
            var statusBar = window.FindControl<Border>("BottomStatusBar")!;
            Assert.True(topMenu.IsVisible);
            Assert.True(statusBar.IsVisible);
            Assert.True(statusBar.Bounds.Height >= 27);

            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            Assert.False(topMenu.IsVisible);
            Assert.False(statusBar.IsVisible);
            Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);

            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            Assert.True(topMenu.IsVisible);
            Assert.Equal(WindowDecorations.Full, window.WindowDecorations);

            // 5. Windows share the branded icon supplied by the application.
            var icon = Assert.IsType<WindowIcon>(Avalonia.Application.Current!.Resources["TaskManagerIcon"]);
            Assert.Same(icon, window.Icon);
            var dialog = new Window();
            dialog.Show();
            try
            {
                Assert.Same(icon, dialog.Icon);
            }
            finally
            {
                dialog.Close();
            }

            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);

            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [AvaloniaFact]
    public async Task LiveOsUi_CapturesAllTabsAndResourceMonitorScreenshots_WhenConfigured()
    {
        var outDir = Environment.GetEnvironmentVariable("TASKMGR_SCREENSHOT_DIR");
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_liveui_{Guid.NewGuid():N}.json");

        try
        {
            var platform = PlatformMonitorFactory.CreateForCurrentOs();
            using var engine = new MonitoringEngine(platform);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();
            settings.ShowAllUsersProcesses = true;
            settings.ShowKernelTimes = true;
            settings.CpuHistoryPerCore = true;
            settings.ShowProcessesAsTree = true;
            settings.NetworkTabAlwaysActive = true;
            settings.NetworkShowBytesSent = true;
            settings.NetworkShowBytesReceived = true;

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow
            {
                DataContext = vm,
                Width = 1060,
                Height = 660
            };
            window.Show();

            // Sample several live ticks so CPU/Memory/Network oscilloscope curves have real waveform data!
            for (int i = 0; i < 6; i++)
            {
                var snap = engine.Poll(true, true, true, true);
                vm.ApplySnapshotOnUiThread(snap, true);
                Dispatcher.UIThread.RunJobs();
                if (i < 5) await Task.Delay(120);
            }

            string[] tabSlugs = ["01_applications", "02_processes", "03_services", "04_performance", "05_networking"];
            for (int t = 0; t < 5; t++)
            {
                vm.SelectedTabIndex = t;
                Dispatcher.UIThread.RunJobs();
                var bmp = window.CaptureRenderedFrame();
                Assert.NotNull(bmp);

                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    Directory.CreateDirectory(outDir);
                    bmp!.Save(Path.Combine(outDir, $"{tabSlugs[t]}.png"), PngBitmapEncoderOptions.Default);
                }
            }

            if (!string.IsNullOrWhiteSpace(outDir))
            {
                vm.SelectedTabIndex = 1;
                if (platform.Npu?.DeviceName != null)
                {
                    Assert.True(vm.HasNpu);
                    Assert.NotEmpty(vm.NpuHistory);
                    if (OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("TASKMGR_REQUIRE_ANE") == "1")
                        Assert.Contains(vm.NpuHistory, double.IsFinite);
                }
                var metrics = window.FindControl<DataGrid>("ProcessesGrid")!;
                Assert.Equal(6, vm.GpuHistory.Count);
                if (Environment.GetEnvironmentVariable("TASKMGR_REQUIRE_GPU") == "1")
                    Assert.Contains(vm.GpuHistory, double.IsFinite);
                var live = platform.Accelerators?.Sample(platform.Processes.GetProcesses(true)).Counters;
                if (live is { Count: > 0 } && live.Any(c => !c.IsNpu))
                    Assert.Contains(vm.FilteredProcesses, p => p.GpuUsagePercent.HasValue);
                metrics.Columns.Single(c => c.Tag is ProcessColumnId.GpuUsage)
                    .Sort(System.ComponentModel.ListSortDirection.Descending);
                Dispatcher.UIThread.RunJobs();
                using var sorted = window.CaptureRenderedFrame();
                sorted!.Save(Path.Combine(outDir, "gpu.png"), PngBitmapEncoderOptions.Default);
                window.Width = 520;
                window.Height = 400;
                foreach (var theme in new[] { "light", "dark" })
                {
                    vm.SetTheme(theme);
                    window.FindControl<CheckBox>("ShowProcessTreeCheckBox")!.Focus();
                    Dispatcher.UIThread.RunJobs();
                    using var compact = window.CaptureRenderedFrame();
                    compact!.Save(Path.Combine(outDir, $"compact-{theme}.png"), PngBitmapEncoderOptions.Default);
                    vm.SelectedTabIndex = 3;
                    Dispatcher.UIThread.RunJobs();
                    using var perf = window.CaptureRenderedFrame();
                    perf!.Save(Path.Combine(outDir, $"performance-{theme}.png"), PngBitmapEncoderOptions.Default);
                    vm.SelectedTabIndex = 1;
                }
                window.Width = 1060;
                window.Height = 660;
                vm.SetTheme("light");
                var dialog = vm.OpenSelectColumnsAsync();
                Dispatcher.UIThread.RunJobs();
                var selector = Assert.Single(window.OwnedWindows);
                using var frame = selector.CaptureRenderedFrame();
                frame!.Save(Path.Combine(outDir, "columns.png"), PngBitmapEncoderOptions.Default);
                selector.Close();
                await dialog;
            }

            // Capture Tiny Footprint Mode on Performance tab
            vm.SelectedTabIndex = 3;
            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            var tinyBmp = window.CaptureRenderedFrame();
            Assert.NotNull(tinyBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                tinyBmp!.Save(Path.Combine(outDir, "07_tiny_footprint.png"), PngBitmapEncoderOptions.Default);
            vm.ToggleTinyFootprint();

            // Capture Resource Monitor Window (5-segment Physical Memory + Disk I/O)
            var resMon = new ResourceMonitorWindow(vm);
            resMon.Show();
            Dispatcher.UIThread.RunJobs();
            var resBmp = resMon.CaptureRenderedFrame();
            Assert.NotNull(resBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                resBmp!.Save(Path.Combine(outDir, "08_resource_monitor.png"), PngBitmapEncoderOptions.Default);

            // Capture Dark Mode screenshots for Processes, Performance, and Resource Monitor
            vm.SetTheme("dark");
            vm.SelectedTabIndex = 1;
            vm.SelectedProcess = vm.FilteredProcesses.Skip(2).FirstOrDefault();
            Dispatcher.UIThread.RunJobs();
            var darkProcBmp = window.CaptureRenderedFrame();
            Assert.NotNull(darkProcBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                darkProcBmp!.Save(Path.Combine(outDir, "09_dark_processes.png"), PngBitmapEncoderOptions.Default);

            vm.SelectedTabIndex = 3;
            Dispatcher.UIThread.RunJobs();
            var darkPerfBmp = window.CaptureRenderedFrame();
            Assert.NotNull(darkPerfBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                darkPerfBmp!.Save(Path.Combine(outDir, "10_dark_performance.png"), PngBitmapEncoderOptions.Default);

            var darkResBmp = resMon.CaptureRenderedFrame();
            Assert.NotNull(darkResBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                darkResBmp!.Save(Path.Combine(outDir, "11_dark_resource_monitor.png"), PngBitmapEncoderOptions.Default);

            vm.SetTheme("light");

            resMon.Close();
            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [AvaloniaFact]
    public void DataGrids_PreserveVerticalScrollOffset_AndSelectedRecord_AcrossPeriodicRefreshes()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_scroll_{Guid.NewGuid():N}.json");
        try
        {
            var fake = new LargeListFakePlatformMonitorSuite(rowCount: 160);
            var engine = new MonitoringEngine(fake);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow
            {
                DataContext = vm,
                Width = 760,
                Height = 420
            };
            window.Show();

            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false), true);
            Dispatcher.UIThread.RunJobs();

            // 1. ProcessesGrid: scroll down to row #110 and select it
            vm.SelectedTabIndex = 1;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;
            var targetProc = vm.FilteredProcesses.First(p => p.Pid == 5110);
            vm.SelectedProcess = targetProc;
            procGrid.ScrollIntoView(targetProc, procGrid.Columns[0]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var procVScroll = procGrid.GetVisualDescendants()
                .OfType<ScrollBar>()
                .First(sb => sb.Name == "PART_VerticalScrollbar");
            double procOffsetBefore = procVScroll.Value;
            Assert.True(procOffsetBefore > 0, $"Expected ProcessesGrid vertical scroll > 0, actual: {procOffsetBefore}");

            // Advance 3 periodic ticks: scroll offset and selected PID must NOT jump to top
            for (int tick = 0; tick < 3; tick++)
            {
                fake.AdvanceTick();
                vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            Assert.Equal(5110, vm.SelectedProcess?.Pid);
            Assert.Equal(procOffsetBefore, procVScroll.Value, precision: 1);

            // Also scroll further to bottom without changing selection (selected row #110 is above bottom row #159)
            var bottomProc = vm.FilteredProcesses.Last();
            procGrid.ScrollIntoView(bottomProc, procGrid.Columns[0]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            double bottomOffsetBefore = procVScroll.Value;
            Assert.True(bottomOffsetBefore > procOffsetBefore);

            fake.AdvanceTick();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(5110, vm.SelectedProcess?.Pid);
            Assert.Equal(bottomOffsetBefore, procVScroll.Value, precision: 1);

            // Active scroll pause: while user is scrolling, periodic tick defers table mutation and flushes cleanly after release
            long wsBeforeScrollHold = vm.FilteredProcesses.First(p => p.Pid == 5110).WorkingSetBytes;
            vm.SetTableScrollInteraction(true);
            fake.AdvanceTick();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(wsBeforeScrollHold, vm.FilteredProcesses.First(p => p.Pid == 5110).WorkingSetBytes);
            Assert.Equal(bottomOffsetBefore, procVScroll.Value, precision: 1);

            vm.SetTableScrollInteraction(false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(vm.FilteredProcesses.First(p => p.Pid == 5110).WorkingSetBytes > wsBeforeScrollHold);
            Assert.Equal(bottomOffsetBefore, procVScroll.Value, precision: 1);

            // 2. ServicesGrid: scroll down to service #115 and run periodic refresh
            vm.SelectedTabIndex = 2;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var svcGrid = window.FindControl<DataGrid>("ServicesGrid")!;
            var targetSvc = vm.Services.First(s => s.Name == "svc_115");
            vm.SelectedService = targetSvc;
            svcGrid.ScrollIntoView(targetSvc, svcGrid.Columns[0]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var svcVScroll = svcGrid.GetVisualDescendants()
                .OfType<ScrollBar>()
                .First(sb => sb.Name == "PART_VerticalScrollbar");
            double svcOffsetBefore = svcVScroll.Value;
            Assert.True(svcOffsetBefore > 0, $"Expected ServicesGrid vertical scroll > 0, actual: {svcOffsetBefore}");

            fake.AdvanceTick();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal("svc_115", vm.SelectedService?.Name);
            Assert.Equal(svcOffsetBefore, svcVScroll.Value, precision: 1);

            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [AvaloniaFact]
    public void MainTabs_ActiveTabHasNoSelectedPipeRedBar_AndConnectsSeamlesslyToContentBorder()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_tabs_{Guid.NewGuid():N}.json");
        try
        {
            var fake = new FakePlatformMonitorSuite();
            var engine = new MonitoringEngine(fake);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            vm.SelectedTabIndex = 0;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var mainTabs = window.FindControl<TabControl>("MainTabs")!;
            var tabItems = mainTabs.Items.OfType<TabItem>().ToList();
            Assert.Equal(5, tabItems.Count);
            Assert.DoesNotContain(tabItems, t =>
                (t.Header?.ToString() ?? string.Empty).Contains("Пользователи", StringComparison.OrdinalIgnoreCase) ||
                (t.Header?.ToString() ?? string.Empty).Contains("Users", StringComparison.OrdinalIgnoreCase));

            var firstTab = mainTabs.GetVisualDescendants().OfType<TabItem>().First();
            Assert.True(firstTab.FontWeight >= Avalonia.Media.FontWeight.SemiBold);

            var selectedPipe = firstTab.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Name == "PART_SelectedPipe" && b.IsVisible);
            Assert.Null(selectedPipe);

            var contentBorder = mainTabs.GetVisualDescendants()
                .OfType<Border>()
                .FirstOrDefault(b => b.Name == "PART_TabContentBorder");
            Assert.NotNull(contentBorder);

            // Performance tab per-core CPU history graphs must NOT display "ЦП 0", "ЦП 1" overlay text
            vm.CpuHistoryPerCore = true;
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false), true);
            vm.SelectedTabIndex = 3;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var perfGrid = window.FindControl<Grid>("PerformanceRootGrid")!;
            var coreOscilloscopes = perfGrid.GetVisualDescendants()
                .OfType<TaskManager.Controls.OscilloscopeGraphControl>()
                .Where(g => g.IsVisible)
                .ToList();
            Assert.NotEmpty(coreOscilloscopes);
            Assert.All(coreOscilloscopes, g => Assert.True(string.IsNullOrEmpty(g.OverlayLabel)));

            // Selected DataGridRow must use a calm neutral gray background (not bright blue #CDE8FF or OS accent color)
            vm.SelectedTabIndex = 1;
            vm.SelectedProcess = vm.FilteredProcesses.First();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;
            var selectedRow = procGrid.GetVisualDescendants()
                .OfType<DataGridRow>()
                .First(r => ReferenceEquals(r.DataContext, vm.SelectedProcess));

            string rowTreeDump = string.Join(" | ", selectedRow.GetVisualDescendants().Select(v =>
            {
                string fillInfo = v switch
                {
                    Avalonia.Controls.Shapes.Shape sh => $"Fill={sh.Fill},Stroke={sh.Stroke},Op={sh.Opacity}",
                    Border bd => $"Bg={bd.Background},Border={bd.BorderBrush},Op={bd.Opacity}",
                    Panel pn => $"Bg={pn.Background},Op={pn.Opacity}",
                    _ => ""
                };
                return $"{v.GetType().Name}#{v.Name}[{fillInfo}]";
            }));

            var bgRect = selectedRow.GetVisualDescendants()
                .OfType<Avalonia.Controls.Shapes.Rectangle>()
                .FirstOrDefault(r => r.Name == "BackgroundRectangle");
            Assert.NotNull(bgRect);

            var fillBrush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(bgRect!.Fill);
            var fillColor = fillBrush.Color;
            bool isNeutralGray =
                Math.Abs(fillColor.R - fillColor.G) <= 6 &&
                Math.Abs(fillColor.G - fillColor.B) <= 6 &&
                fillColor.R is >= 200 and <= 238;
            Assert.True(isNeutralGray, $"Expected neutral gray selection fill, got {fillColor} (rowBg={selectedRow.Background}). Tree: {rowTreeDump}");

            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [AvaloniaFact]
    public void ColumnHeaders_UseFullColumnWidthWhenNarrowed_WithoutInvisibleRightDeadZone()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_tree_hdr_{Guid.NewGuid():N}.json");
        try
        {
            var fake = new TreeFakePlatformMonitorSuite();
            var engine = new MonitoringEngine(fake);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();
            settings.ShowAllUsersProcesses = true;

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow
            {
                DataContext = vm,
                Width = 760,
                Height = 500
            };
            window.Show();

            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false), true);
            vm.SelectedTabIndex = 1;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // Narrow the "Имя пользователя" column and verify no large invisible right-side dead zone steals width
            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;
            var userCol = procGrid.Columns.Single(c => c.Tag is ProcessColumnId.UserName);
            procGrid.ScrollIntoView(vm.FilteredProcesses.First(), userCol);
            userCol.Width = new DataGridLength(110);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var headers = procGrid.GetVisualDescendants().OfType<DataGridColumnHeader>().ToList();
            var userHeader = headers.First(h => string.Equals(h.Content?.ToString(), TaskManager.Core.Localization.Localizer.Instance["PCol_3"], StringComparison.Ordinal));
            var hdrText = userHeader.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
            Assert.NotNull(hdrText);
            double textRightInHeader = Avalonia.VisualExtensions.TranslatePoint(hdrText!, new Avalonia.Point(hdrText!.Bounds.Width, 0), userHeader)!.Value.X;
            double wastedRightSpace = userHeader.Bounds.Width - textRightInHeader;
            Assert.True(wastedRightSpace <= 12.0,
                $"Column header wastes {wastedRightSpace:0.1}px on the right (headerW={userHeader.Bounds.Width:0.1}, textRight={textRightInHeader:0.1})");

            // CommandLine column is visible by default and renders startup arguments
            Assert.Contains(procGrid.Columns, c => c.Tag is ProcessColumnId id && id == ProcessColumnId.CommandLine);
            Assert.Equal("\"C:\\Windows\\System32\\cmd.exe\" /c build.bat --release",
                vm.FilteredProcesses.First(p => p.Pid == 2000).CommandLine);

            // Process Tree checkbox in bottom bar and Options menu stay synchronized and arrange parent -> child tree
            var bottomTreeCheck = window.FindControl<CheckBox>("ShowProcessTreeCheckBox");
            var menuTreeItem = window.FindControl<MenuItem>("MenuShowProcessTree");
            Assert.NotNull(bottomTreeCheck);
            Assert.NotNull(menuTreeItem);
            Assert.False(vm.ShowProcessesAsTree);

            bottomTreeCheck!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.ShowProcessesAsTree);
            Assert.True(menuTreeItem!.IsChecked);

            var list = vm.FilteredProcesses.ToList();
            int idxExplorer = list.FindIndex(p => p.Pid == 1000);
            int idxCmd = list.FindIndex(p => p.Pid == 2000);
            int idxConhost = list.FindIndex(p => p.Pid == 3000);
            Assert.True(idxExplorer >= 0 && idxCmd == idxExplorer + 1 && idxConhost == idxCmd + 1,
                $"Expected explorer -> cmd -> conhost contiguous hierarchy, got indices {idxExplorer}, {idxCmd}, {idxConhost}");
            Assert.Contains("└─", list[idxCmd].TreeDisplayImageName);
            Assert.Contains("└─", list[idxConhost].TreeDisplayImageName);

            // Unchecking from Options menu restores flat order without prefixes
            vm.ShowProcessesAsTree = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(bottomTreeCheck.IsChecked == true);
            Assert.All(vm.FilteredProcesses, p => Assert.Equal(string.Empty, p.TreePrefix));

            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }

    [AvaloniaFact]
    public void ThemeMode_SwitchesLiveBetweenLightAndDark_AndPersistsSetting()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"tm_theme_{Guid.NewGuid():N}.json");
        try
        {
            var fake = new FakePlatformMonitorSuite();
            var engine = new MonitoringEngine(fake);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();

            using var vm = new MainWindowViewModel(engine, settingsSvc, settings, startTimer: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            vm.ApplySnapshotOnUiThread(engine.Poll(true, true, false, false), true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var outerDock = window.FindControl<DockPanel>("OuterFrameDock")!;
            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;

            // Default: Light mode
            Assert.False(vm.IsDarkMode);
            Assert.True(vm.IsLightMode);
            Assert.Equal(Avalonia.Styling.ThemeVariant.Light, window.ActualThemeVariant);
            var lightBg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(outerDock.Background);
            Assert.True(lightBg.Color.R > 200, $"Expected light frame background, got {lightBg.Color}");

            // Switch to Dark mode
            vm.SetTheme("dark");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.True(vm.IsDarkMode);
            Assert.False(vm.IsLightMode);
            Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, window.ActualThemeVariant);
            var darkBg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(outerDock.Background);
            Assert.True(darkBg.Color.R < 55 && darkBg.Color.G < 60 && darkBg.Color.B < 70,
                $"Expected dark frame background, got {darkBg.Color}");
            var darkGridBg = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(procGrid.Background);
            Assert.True(darkGridBg.Color.R < 55, $"Expected dark DataGrid background, got {darkGridBg.Color}");

            // Persist & reload verification
            vm.SaveSettings();
            var reloaded = settingsSvc.Load();
            Assert.True(reloaded.IsDarkMode);

            // Switch back to Light mode
            vm.SetTheme("light");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.False(vm.IsDarkMode);
            Assert.Equal(Avalonia.Styling.ThemeVariant.Light, window.ActualThemeVariant);

            window.Close();
        }
        finally
        {
            if (Avalonia.Application.Current is not null)
                Avalonia.Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }
}

internal sealed class TreeFakePlatformMonitorSuite
    : IPlatformMonitorSuite, IProcessProvider, IPerformanceProvider, IWindowProvider, IServiceProviderBackend, INetworkProvider, IUserSessionProvider
{
    public string PlatformName => "FakeTreeOS";
    public IProcessProvider Processes => this;
    public IPerformanceProvider Performance => this;
    public IWindowProvider Windows => this;
    public IServiceProviderBackend Services => this;
    public INetworkProvider Network => this;
    public IUserSessionProvider Users => this;
    public bool IsElevated => true;
    public string CurrentUserName => "admin";

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers) =>
    [
        // Deliberately unsorted / interleaved order so flat order != tree order
        new ProcessRawSample { Pid = 3000, ParentPid = 2000, ImageName = "conhost.exe", UserName = "admin", SessionId = 1, CommandLine = "conhost.exe 0x4" },
        new ProcessRawSample { Pid = 1000, ParentPid = 4, ImageName = "explorer.exe", UserName = "admin", SessionId = 1, CommandLine = "C:\\Windows\\explorer.exe" },
        new ProcessRawSample { Pid = 9000, ParentPid = 4, ImageName = "svchost.exe", UserName = "SYSTEM", SessionId = 0, CommandLine = "C:\\Windows\\System32\\svchost.exe -k netsvcs -p" },
        new ProcessRawSample { Pid = 2000, ParentPid = 1000, ImageName = "cmd.exe", UserName = "admin", SessionId = 1, CommandLine = "\"C:\\Windows\\System32\\cmd.exe\" /c build.bat --release" }
    ];

    public SystemPerformanceRawSample GetSystemPerformance() => new()
    {
        Cores = [new LogicalCoreRawTimes(0, 0, 1000, 100, 200)],
        InstalledPhysicalMb = 4096,
        TotalPhysicalMb = 4000,
        InUseMb = 2000,
        AvailableMb = 2000,
        TotalProcesses = 4
    };

    public IReadOnlyList<AppWindowInfo> GetApplicationWindows() => [];
    public IReadOnlyList<ServiceInfo> GetServices() => [];
    public IReadOnlyList<NetworkAdapterRawSample> GetNetworkAdapters() => [];
    public IReadOnlyList<UserSessionInfo> GetUserSessions() => [];
    public OperationResult TerminateProcess(int pid, bool killTree) => new(true, "OK");
    public OperationResult SetPriority(int pid, ProcessPriorityLevel priority) => new(true, "OK");
    public ProcessorAffinityInfo? GetAffinity(int pid) => new(1, 0, 4, 0xF);
    public OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask) => new(true, "OK");
    public OperationResult SetUacVirtualization(int pid, bool enabled) => new(true, "OK");
    public OperationResult CreateDumpFile(int pid, string processName) => new(true, "/tmp/fake.dmp");
    public OperationResult OpenFileLocation(string imagePath) => new(true, "OK");
    public OperationResult OpenFileProperties(string imagePath) => new(true, "OK");
    public OperationResult RestartElevated(string[] args) => new(true, "OK");
    public OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung) => new(true, "OK");
    public OperationResult SwitchToWindow(nint windowHandle) => new(true, "OK");
    public OperationResult BringToFront(nint windowHandle) => new(true, "OK");
    public OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode) => new(true, "OK");
    public OperationResult StartNewTask(string command, bool runAsAdmin) => new(true, "OK");
    public OperationResult OpenSystemTerminal() => new(true, "OK");
    public OperationResult StartService(string serviceName) => new(true, "OK");
    public OperationResult StopService(string serviceName) => new(true, "OK");
    public OperationResult OpenNativeServicesManager() => new(true, "OK");
    public OperationResult DisconnectSession(int sessionId) => new(true, "OK");
    public OperationResult LogoffSession(int sessionId) => new(true, "OK");
    public OperationResult SendMessage(int sessionId, string title, string message) => new(true, "OK");
    public OperationResult ConnectSession(int sessionId) => new(true, "OK");
    public OperationResult RemoteControlSession(int sessionId) => new(true, "OK");
}

internal sealed class LargeListFakePlatformMonitorSuite(int rowCount)
    : IPlatformMonitorSuite, IProcessProvider, IPerformanceProvider, IWindowProvider, IServiceProviderBackend, INetworkProvider, IUserSessionProvider
{
    private int currentTick;

    public string PlatformName => "FakeLargeOS";
    public IProcessProvider Processes => this;
    public IPerformanceProvider Performance => this;
    public IWindowProvider Windows => this;
    public IServiceProviderBackend Services => this;
    public INetworkProvider Network => this;
    public IUserSessionProvider Users => this;
    public bool IsElevated => true;
    public string CurrentUserName => "TestUser";

    public void AdvanceTick() => this.currentTick++;

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers)
    {
        var list = new List<ProcessRawSample>(rowCount);
        for (int i = 0; i < rowCount; i++)
        {
            int pid = 5000 + i;
            list.Add(new ProcessRawSample
            {
                Pid = pid,
                ImageName = $"worker_{i:D3}.exe",
                UserName = "TestUser",
                SessionId = 1,
                TotalCpuTime = TimeSpan.FromMilliseconds(50 + this.currentTick * 10 + i),
                WorkingSetBytes = (12_000 + i * 64 + this.currentTick * 128) * 1024L,
                PrivateWorkingSetBytes = (10_000 + i * 64 + this.currentTick * 128) * 1024L,
                Threads = 4,
                Handles = 100 + i,
                Description = $"Worker process {i}"
            });
        }
        return list;
    }

    public SystemPerformanceRawSample GetSystemPerformance() => new()
    {
        Cores = [new LogicalCoreRawTimes(0, 0, (ulong)(1000 + this.currentTick * 80), (ulong)(100 + this.currentTick * 5), (ulong)(200 + this.currentTick * 15))],
        InstalledPhysicalMb = 8192,
        TotalPhysicalMb = 8000,
        InUseMb = 3000,
        ModifiedMb = 100,
        StandbyMb = 3000,
        FreeMb = 1900,
        CachedMb = 3100,
        AvailableMb = 4900,
        TotalProcesses = rowCount,
        TotalThreads = rowCount * 4,
        TotalHandles = rowCount * 120,
        UpTime = TimeSpan.FromHours(3),
        CommitCurrentMb = 3500,
        CommitLimitMb = 12000
    };

    public IReadOnlyList<AppWindowInfo> GetApplicationWindows()
    {
        var list = new List<AppWindowInfo>(40);
        for (int i = 0; i < 40; i++)
            list.Add(new AppWindowInfo(2000 + i, $"Window {i} - Tick {this.currentTick}", AppWindowStatus.Running, 5000 + i, $"worker_{i:D3}"));
        return list;
    }

    public IReadOnlyList<ServiceInfo> GetServices()
    {
        var list = new List<ServiceInfo>(rowCount);
        for (int i = 0; i < rowCount; i++)
            list.Add(new ServiceInfo($"svc_{i:D3}", 5000 + i, $"Service Description {i}", ServiceRunStatus.Running, "netsvcs"));
        return list;
    }

    public IReadOnlyList<NetworkAdapterRawSample> GetNetworkAdapters() =>
    [
        new NetworkAdapterRawSample
        {
            AdapterId = "eth0",
            AdapterName = "Ethernet",
            AdapterDescription = "Test NIC",
            LinkSpeedBitsPerSec = 1_000_000_000,
            IsOperational = true,
            StateText = "Operational",
            BytesReceived = 100_000 + this.currentTick * 1024,
            BytesSent = 50_000 + this.currentTick * 512
        }
    ];

    public IReadOnlyList<UserSessionInfo> GetUserSessions() =>
        [new UserSessionInfo("TestUser", 1, "Active", "", "Console", true)];

    public OperationResult TerminateProcess(int pid, bool killTree) => new(true, "OK");
    public OperationResult SetPriority(int pid, ProcessPriorityLevel priority) => new(true, "OK");
    public ProcessorAffinityInfo? GetAffinity(int pid) => new(1, 0, 8, 0xFF);
    public OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask) => new(true, "OK");
    public OperationResult SetUacVirtualization(int pid, bool enabled) => new(true, "OK");
    public OperationResult CreateDumpFile(int pid, string processName) => new(true, "/tmp/fake.dmp");
    public OperationResult OpenFileLocation(string imagePath) => new(true, "OK");
    public OperationResult OpenFileProperties(string imagePath) => new(true, "OK");
    public OperationResult RestartElevated(string[] args) => new(true, "OK");
    public OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung) => new(true, "OK");
    public OperationResult SwitchToWindow(nint windowHandle) => new(true, "OK");
    public OperationResult BringToFront(nint windowHandle) => new(true, "OK");
    public OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode) => new(true, "OK");
    public OperationResult StartNewTask(string command, bool runAsAdmin) => new(true, "OK");
    public OperationResult OpenSystemTerminal() => new(true, "OK");
    public OperationResult StartService(string serviceName) => new(true, "OK");
    public OperationResult StopService(string serviceName) => new(true, "OK");
    public OperationResult OpenNativeServicesManager() => new(true, "OK");
    public OperationResult DisconnectSession(int sessionId) => new(true, "OK");
    public OperationResult LogoffSession(int sessionId) => new(true, "OK");
    public OperationResult SendMessage(int sessionId, string title, string message) => new(true, "OK");
    public OperationResult ConnectSession(int sessionId) => new(true, "OK");
    public OperationResult RemoteControlSession(int sessionId) => new(true, "OK");
}
