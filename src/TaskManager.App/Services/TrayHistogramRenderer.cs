using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TaskManager.App.Services;

public static class TrayHistogramRenderer
{
    /// <summary>
    /// Renders a live 32x32 Windows 7 Task Manager CPU histogram/bar icon in memory (BGRA8888 premultiplied).
    /// </summary>
    public static WriteableBitmap RenderCpuBitmap(
        IReadOnlyList<double> cpuTotalHistory,
        IReadOnlyList<double> cpuKernelHistory,
        double currentCpuPercent,
        bool showKernelTimes)
    {
        const int size = 32;
        var bmp = new WriteableBitmap(
            new PixelSize(size, size),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var fb = bmp.Lock())
        {
            unsafe
            {
                uint* px = (uint*)fb.Address;
                int stride = fb.RowBytes / 4;

                const uint borderOuter = 0xFF404040; // Dark gray Win32 border
                const uint borderInner = 0xFF005500; // Subtle dark green bezel
                const uint bgBlack = 0xFF001800;     // Deep oscilloscope dark green/black
                const uint gridGreen = 0xFF004820;   // Unlit grid lines
                const uint barGreen = 0xFF00FF00;    // Bright Win7 CPU green
                const uint barRed = 0xFFFF2020;      // Kernel time red

                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        uint c;
                        if (x == 0 || y == 0 || x == size - 1 || y == size - 1)
                            c = borderOuter;
                        else if (x == 1 || y == 1 || x == size - 2 || y == size - 2)
                            c = borderInner;
                        else if (y % 6 == 0 || x % 6 == 0)
                            c = gridGreen;
                        else
                            c = bgBlack;

                        px[y * stride + x] = c;
                    }
                }

                int plotLeft = 2;
                int plotRight = size - 3;
                int plotTop = 2;
                int plotBottom = size - 3;
                int plotWidth = plotRight - plotLeft + 1;
                int plotHeight = plotBottom - plotTop + 1;

                if (cpuTotalHistory.Count > 1)
                {
                    for (int col = 0; col < plotWidth; col++)
                    {
                        int histIdx = cpuTotalHistory.Count - plotWidth + col;
                        double totalPct = histIdx >= 0 ? Math.Clamp(cpuTotalHistory[histIdx], 0, 100) : 0;
                        double kernelPct = showKernelTimes && histIdx >= 0 && histIdx < cpuKernelHistory.Count
                            ? Math.Clamp(cpuKernelHistory[histIdx], 0, totalPct)
                            : 0;

                        int totalFill = (int)Math.Round(totalPct / 100.0 * plotHeight);
                        int kernelFill = (int)Math.Round(kernelPct / 100.0 * plotHeight);

                        int x = plotLeft + col;
                        for (int h = 0; h < totalFill; h++)
                        {
                            int y = plotBottom - h;
                            px[y * stride + x] = h < kernelFill ? barRed : barGreen;
                        }
                    }
                }
                else
                {
                    int fill = (int)Math.Round(Math.Clamp(currentCpuPercent, 0, 100) / 100.0 * plotHeight);
                    for (int h = 0; h < fill; h++)
                    {
                        int y = plotBottom - h;
                        if (y % 3 == 0) continue; // LED segment gap
                        for (int x = plotLeft + 2; x <= plotRight - 2; x++)
                            px[y * stride + x] = barGreen;
                    }
                }
            }
        }

        return bmp;
    }

    public static WindowIcon CreateTrayWindowIcon(
        IReadOnlyList<double> cpuTotalHistory,
        IReadOnlyList<double> cpuKernelHistory,
        double currentCpuPercent,
        bool showKernelTimes)
    {
        using var bmp = RenderCpuBitmap(cpuTotalHistory, cpuKernelHistory, currentCpuPercent, showKernelTimes);
        return new WindowIcon(bmp);
    }
}
