using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TaskManager.App.Services;
using TaskManager.App.ViewModels;
using TaskManager.App.Views;
using TaskManager.App.Views.Dialogs;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using Xunit;
using CoreColumns = TaskManager.Core.Models.ColumnDefinitions;

namespace TaskManager.Tests;

public sealed class MainWindowHeadlessUiTests
{
    [AvaloniaFact]
    public void MainWindow_ContextMenus_31And26Columns_CtrlFreeze_TinyFootprint_AndTrayRender()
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

            for (int tab = 1; tab <= 5; tab++)
            {
                vm.SelectedTabIndex = tab;
                Dispatcher.UIThread.RunJobs();
                Assert.False(winMenu.IsVisible);
            }

            // 2. Enable all 31 Process columns & all 26 Networking columns dynamically
            var procGrid = window.FindControl<DataGrid>("ProcessesGrid")!;
            Assert.Equal(5, procGrid.Columns.Count);
            settings.VisibleProcessColumns = CoreColumns.ProcessColumns.Select(c => c.Id).ToList();
            window.RebuildProcessColumns();
            Assert.Equal(31, procGrid.Columns.Count);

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

            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            Assert.False(topMenu.IsVisible);
            Assert.False(statusBar.IsVisible);
            Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);

            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            Assert.True(topMenu.IsVisible);
            Assert.Equal(WindowDecorations.Full, window.WindowDecorations);

            // 5. Tray histogram icon renders 32x32 bitmap cleanly
            using var trayBmp = TrayHistogramRenderer.RenderCpuBitmap([12, 35, 64, 48], [4, 10, 22, 15], 48, showKernelTimes: true);
            Assert.Equal(32, trayBmp.PixelSize.Width);
            Assert.Equal(32, trayBmp.PixelSize.Height);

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
            var engine = new MonitoringEngine(platform);
            var settingsSvc = new SettingsService(tempCfg);
            var settings = settingsSvc.Load();
            settings.ShowAllUsersProcesses = true;
            settings.ShowKernelTimes = true;
            settings.CpuHistoryPerCore = true;
            settings.NetworkTabAlwaysActive = true;
            settings.NetworkShowBytesSent = true;
            settings.NetworkShowBytesReceived = true;
            // Enable extra high-signal diagnostic columns on Processes tab for rich preview
            settings.VisibleProcessColumns =
            [
                ProcessColumnId.ImageName,
                ProcessColumnId.Pid,
                ProcessColumnId.UserName,
                ProcessColumnId.CpuUsage,
                ProcessColumnId.PrivateWorkingSet,
                ProcessColumnId.Threads,
                ProcessColumnId.Handles,
                ProcessColumnId.Description
            ];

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

            string[] tabSlugs = ["01_applications", "02_processes", "03_services", "04_performance", "05_networking", "06_users"];
            for (int t = 0; t < 6; t++)
            {
                vm.SelectedTabIndex = t;
                Dispatcher.UIThread.RunJobs();
                var bmp = window.CaptureRenderedFrame();
                Assert.NotNull(bmp);

                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    Directory.CreateDirectory(outDir);
                    bmp!.Save(Path.Combine(outDir, $"{tabSlugs[t]}.png"));
                }
            }

            // Capture Tiny Footprint Mode on Performance tab
            vm.SelectedTabIndex = 3;
            vm.ToggleTinyFootprint();
            Dispatcher.UIThread.RunJobs();
            var tinyBmp = window.CaptureRenderedFrame();
            Assert.NotNull(tinyBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                tinyBmp!.Save(Path.Combine(outDir, "07_tiny_footprint.png"));
            vm.ToggleTinyFootprint();

            // Capture Resource Monitor Window (5-segment Physical Memory + Disk I/O)
            var resMon = new ResourceMonitorWindow(vm);
            resMon.Show();
            Dispatcher.UIThread.RunJobs();
            var resBmp = resMon.CaptureRenderedFrame();
            Assert.NotNull(resBmp);
            if (!string.IsNullOrWhiteSpace(outDir))
                resBmp!.Save(Path.Combine(outDir, "08_resource_monitor.png"));

            resMon.Close();
            window.Close();
        }
        finally
        {
            if (File.Exists(tempCfg)) File.Delete(tempCfg);
        }
    }
}
