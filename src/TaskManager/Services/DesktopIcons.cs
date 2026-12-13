using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TaskManager.Core.Models;

namespace TaskManager.Services;

internal sealed class DesktopIcons(Application app, TrayIcon? tray)
{
    private (IconDesign Design, bool Dark)? _current;

    public void Apply(IconDesign design, bool dark)
    {
        if (_current == (design, dark)) return;

        if (_current?.Dark != dark)
        {
            foreach (var option in Enum.GetValues<IconDesign>())
            {
                using var preview = AssetLoader.Open(ApplicationIcon(option, dark));
                app.Resources[$"IconPreview{option}"] = Bitmap.DecodeToWidth(preview, 40, BitmapInterpolationMode.HighQuality);
            }
        }

        using var stream = AssetLoader.Open(ApplicationIcon(design, dark));
        using var bitmap = new Bitmap(stream);
        app.Resources["TaskManagerIcon"] = new WindowIcon(bitmap);

        if (OperatingSystem.IsMacOS() && app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
        {
            var png = new byte[stream.Length];
            stream.Position = 0;
            stream.ReadExactly(png);
            MacDockIcon.Set(png);
        }

        // A macOS template uses alpha only. AppKit tints it against the actual
        // menu bar, including when its appearance differs from the system theme.
        if (tray is not null && (!OperatingSystem.IsMacOS() || _current?.Design != design))
        {
            using var mask = AssetLoader.Open(TrayMask(design, dark && !OperatingSystem.IsMacOS()));
            using var icon = new Bitmap(mask);
            tray.Icon = new WindowIcon(icon);
        }
        _current = (design, dark);
    }

    private const string Root = "avares://TaskManager/Assets/Icons/";

    private static Uri ApplicationIcon(IconDesign design, bool dark) =>
        new($"{Root}{(dark ? "Dark/" : "")}{design}.png");

    internal static Uri TrayMask(IconDesign design, bool dark) =>
        new($"{Root}Tray/{design}{(dark ? "-dark" : "")}.png");
}
