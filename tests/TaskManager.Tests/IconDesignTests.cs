using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using TaskManager.Services;
using TaskManager.ViewModels;
using TaskManager.Views;
using Xunit;

namespace TaskManager.Tests;

public sealed class IconDesignTests
{
    [AvaloniaFact]
    public void TrayIcons_AreDistinctTransparentMasks_AndInvertWithoutChangingShape()
    {
        var masks = new HashSet<string>();
        foreach (var design in Enum.GetValues<IconDesign>())
        {
            using var lightStream = AssetLoader.Open(DesktopIcons.TrayMask(design, dark: false));
            using var darkStream = AssetLoader.Open(DesktopIcons.TrayMask(design, dark: true));
            using var light = SKBitmap.Decode(lightStream);
            using var dark = SKBitmap.Decode(darkStream);
            Assert.Equal(light.Info.Size, dark.Info.Size);
            var black = light.Pixels;
            var white = dark.Pixels;
            Assert.Contains(black, pixel => pixel.Alpha == 255);
            Assert.InRange(black.Count(pixel => pixel.Alpha > 0), black.Length / 10, black.Length / 2);
            for (int i = 0; i < black.Length; i++)
            {
                Assert.Equal(black[i].Alpha, white[i].Alpha);
                if (black[i].Alpha == 0) continue;
                Assert.Equal(SKColors.Black.WithAlpha(black[i].Alpha), black[i]);
                Assert.Equal(SKColors.White.WithAlpha(white[i].Alpha), white[i]);
            }
            Assert.True(masks.Add(Convert.ToBase64String(black.Select(p => p.Alpha).ToArray())));
        }
    }

    [AvaloniaFact]
    public void ActiveWindows_ChangeIconTogether_ForEachDesignAndSystemTheme()
    {
        var app = Application.Current!;
        var icons = new DesktopIcons(app, null);
        var window = new Window();
        var dialog = new Window();
        window.Show();
        dialog.Show(window);
        try
        {
            foreach (var design in Enum.GetValues<IconDesign>())
            foreach (bool dark in new[] { false, true })
            {
                var previous = window.Icon;
                icons.Apply(design, dark);
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(window.Icon);
                Assert.NotSame(previous, window.Icon);
                Assert.Same(window.Icon, dialog.Icon);
                icons.Apply(design, dark);
                Assert.Same(window.Icon, app.Resources["TaskManagerIcon"]);
            }
        }
        finally
        {
            dialog.Close();
            window.Close();
            icons.Apply(IconDesign.Pulse, dark: false);
        }
    }

    [Theory]
    [InlineData("""{"IsDarkMode": true}""")]
    [InlineData("""{"IsDarkMode": true, "IconDesign": "UnknownDesign"}""")]
    [InlineData("""{"IsDarkMode": true, "IconDesign": 999}""")]
    public void MissingOrUnknownDesign_PreservesOtherPreferences(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            var settings = new SettingsService(path).Load();
            Assert.Equal(IconDesign.Pulse, settings.IconDesign);
            Assert.True(settings.IsDarkMode);
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public void IconMenu_SelectsOneDesign_PersistsAndResets()
    {
        string path = Path.GetTempFileName();
        try
        {
            var service = new SettingsService(path);
            using var engine = new MonitoringEngine(new FakePlatformMonitorSuite());
            using var vm = new MainWindowViewModel(engine, service, new TaskManagerSettings(), startTimer: false);
            var window = new MainWindow { DataContext = vm };
            window.Show();
            try
            {
                var menu = window.FindControl<MenuItem>("MenuIconDesign")!;
                void OpenMenu()
                {
                    ((MenuItem)menu.Parent!).Open();
                    Dispatcher.UIThread.RunJobs();
                    menu.Open();
                    Dispatcher.UIThread.RunJobs();
                }
                OpenMenu();
                var items = menu.Items.Cast<MenuItem>().ToArray();
                var designs = Enum.GetValues<IconDesign>();
                Assert.Equal(designs.Length, items.Length);
                Assert.Equal("Пульс", items[0].Header);
                Assert.All(items, item => Assert.NotNull(Assert.IsType<Image>(item.Icon).Source));
                Assert.Same(items[0], Assert.Single(items, item => item.IsChecked));
                foreach (var (item, design) in items.Zip(designs))
                {
                    var topLevel = TopLevel.GetTopLevel(item)!;
                    var point = item.TranslatePoint(new Rect(item.Bounds.Size).Center, topLevel)!.Value;
                    topLevel.MouseDown(point, MouseButton.Left);
                    topLevel.MouseUp(point, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    OpenMenu();
                    Assert.Same(item, Assert.Single(items, other => other.IsChecked));
                    Assert.Equal(design, vm.IconDesign);
                    vm.SaveSettings();
                    Assert.Equal(design, service.Load().IconDesign);
                }

                vm.SetLanguage("en");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Layers", items[^1].Header);
                vm.ResetFactorySettings();
                Assert.Equal(IconDesign.Pulse, vm.IconDesign);
                Assert.Same(items[0], Assert.Single(items, item => item.IsChecked));
            }
            finally { window.Close(); }
        }
        finally { File.Delete(path); }
    }
}
