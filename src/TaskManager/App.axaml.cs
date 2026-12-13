using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using TaskManager.Services;
using TaskManager.ViewModels;
using TaskManager.Views;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager;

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
            var icons = new DesktopIcons(this, _trayIcon);

            // The system bar can have the opposite theme to the TaskManager window.
            void RefreshIcons()
            {
                bool dark = OperatingSystem.IsWindows()
                    ? WindowsTrayTheme.IsDark()
                    : PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
                icons.Apply(_mainVm.IconDesign, dark);
            }

            void OnColorsChanged(object? sender, PlatformColorValues values) => RefreshIcons();
            _mainVm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainWindowViewModel.IconDesign)) RefreshIcons();
            };
            if (OperatingSystem.IsWindows())
                WindowsTrayTheme.Watch(mainWindow, RefreshIcons);
            if (PlatformSettings is not null)
                PlatformSettings.ColorValuesChanged += OnColorsChanged;
            RefreshIcons();
            if (_trayIcon is not null) _trayIcon.IsVisible = true;

            desktop.Exit += (_, _) =>
            {
                if (PlatformSettings is not null)
                    PlatformSettings.ColorValuesChanged -= OnColorsChanged;
                if (_trayIcon is not null)
                    _trayIcon.IsVisible = false;
                _mainVm?.Dispose();
                engine.Dispose();
            };

            _ = _mainVm.RefreshSnapshotAsync(forceEvenIfFrozen: true);
        }
        else
        {
            new DesktopIcons(this, null).Apply(IconDesign.Pulse, dark: false);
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
                ToolTipText = vm.WindowTitle,
                Menu = menu,
                IsVisible = false
            };
            if (OperatingSystem.IsMacOS())
                MacOSProperties.SetIsTemplateIcon(_trayIcon, true);
            _trayIcon.Clicked += (_, _) => mainWindow.RestoreFromTray();

            TrayIcon.SetIcons(this, [_trayIcon]);

            vm.TickUpdated += _ =>
            {
                try
                {
                    if (_trayIcon is not null)
                    {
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
