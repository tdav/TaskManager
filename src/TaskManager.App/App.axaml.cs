using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TaskManager.App.Services;
using TaskManager.App.ViewModels;
using TaskManager.App.Views;
using TaskManager.Core.Localization;
using TaskManager.Core.Services;

namespace TaskManager.App;

public partial class App : Application
{
    private TrayIcon? _trayIcon;
    private MainWindowViewModel? _mainVm;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var settingsService = new SettingsService();
            var settings = args.Any(a => string.Equals(a, "--reset", StringComparison.OrdinalIgnoreCase))
                ? settingsService.ResetToFactoryDefaults()
                : settingsService.Load();

            if (args.Any(a => string.Equals(a, "--all-users", StringComparison.OrdinalIgnoreCase)))
                settings.ShowAllUsersProcesses = true;

            var platform = PlatformMonitorFactory.CreateForCurrentOs();
            var engine = new MonitoringEngine(platform);
            _mainVm = new MainWindowViewModel(engine, settingsService, settings, startTimer: true);

            var mainWindow = new MainWindow
            {
                DataContext = _mainVm
            };
            desktop.MainWindow = mainWindow;

            SetupSystemTray(mainWindow, _mainVm, desktop);

            desktop.Exit += (_, _) =>
            {
                if (_trayIcon is not null)
                    _trayIcon.IsVisible = false;
                _mainVm?.Dispose();
            };

            _ = _mainVm.RefreshSnapshotAsync(forceEvenIfFrozen: true);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupSystemTray(
        MainWindow mainWindow,
        MainWindowViewModel vm,
        IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var loc = Localizer.Instance;
            var initialIcon = TrayHistogramRenderer.CreateTrayWindowIcon([], [], 0, vm.ShowKernelTimes);
            mainWindow.Icon = initialIcon;

            var restoreItem = new NativeMenuItem(loc["Tray_Restore"]);
            restoreItem.Click += (_, _) => mainWindow.RestoreFromTray();

            var topItem = new NativeMenuItem(loc["Tray_AlwaysOnTop"])
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = vm.AlwaysOnTop
            };
            topItem.Click += (_, _) =>
            {
                vm.AlwaysOnTop = !vm.AlwaysOnTop;
                topItem.IsChecked = vm.AlwaysOnTop;
            };

            var exitItem = new NativeMenuItem(loc["Tray_Exit"]);
            exitItem.Click += (_, _) =>
            {
                vm.SaveSettings();
                desktop.Shutdown();
            };

            var menu = new NativeMenu();
            menu.Items.Add(restoreItem);
            menu.Items.Add(topItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new TrayIcon
            {
                Icon = initialIcon,
                ToolTipText = "Диспетчер задач — Загрузка ЦП: 0%",
                Menu = menu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => mainWindow.RestoreFromTray();

            TrayIcon.SetIcons(this, [_trayIcon]);

            vm.TickUpdated += snap =>
            {
                try
                {
                    var icon = TrayHistogramRenderer.CreateTrayWindowIcon(
                        snap.CpuTotalHistory,
                        snap.CpuKernelHistory,
                        snap.Performance.TotalCpuPercent,
                        vm.ShowKernelTimes);
                    mainWindow.Icon = icon;
                    if (_trayIcon is not null)
                    {
                        _trayIcon.Icon = icon;
                        _trayIcon.ToolTipText = $"{vm.WindowTitle}\n{vm.StatusCpuText} | {vm.StatusMemoryText}";
                    }
                    topItem.IsChecked = vm.AlwaysOnTop;
                }
                catch
                {
                    // Headless or trayless environment
                }
            };
        }
        catch
        {
            // Ignore tray initialization failure in headless environments
        }
    }
}
