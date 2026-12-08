using TaskManager.Core.Interfaces;
using TaskManager.Platform.Linux;
using TaskManager.Platform.MacOS;
using TaskManager.Platform.Windows;

namespace TaskManager.App.Services;

public static class PlatformMonitorFactory
{
    public static IPlatformMonitorSuite CreateForCurrentOs()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsPlatformMonitorSuite();
        if (OperatingSystem.IsLinux())
            return new LinuxPlatformMonitorSuite();
        if (OperatingSystem.IsMacOS())
            return new MacPlatformMonitorSuite();

        throw new PlatformNotSupportedException("Unsupported operating system.");
    }
}
