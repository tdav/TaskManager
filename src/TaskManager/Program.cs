using System.Diagnostics;
using Avalonia;
using TaskManager.Platform.MacOS;

namespace TaskManager;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsMacOS() && args is [MacNpuHelper.Argument])
        {
            MacNpuHelper.Run();
            return;
        }

        // Classic Windows 7 Task Manager "fail and bail" design (PDF pp. 1-2):
        // Run at High scheduling priority so UI preempts runaway Normal-priority processes.
        try
        {
            using var current = Process.GetCurrentProcess();
            current.PriorityClass = ProcessPriorityClass.High;
        }
        catch
        {
            // Non-root Unix environments without CAP_SYS_NICE continue at normal priority
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = "com.github.tdav.taskmanager" })
            .WithInterFont()
            .LogToTrace();
}
