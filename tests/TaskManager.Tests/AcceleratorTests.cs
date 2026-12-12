using System.Diagnostics;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using TaskManager.Platform.Linux;
using TaskManager.Platform.MacOS;
using TaskManager.Platform.Windows;
using Xunit;

namespace TaskManager.Tests;

internal sealed class FakeAccelerators : IProcessAcceleratorProvider, INpuTelemetryProvider, IExtendedNpuMonitoring
{
    public string? DeviceName { get; init; } = "Test NPU";
    public bool Configured { get; private set; }
    public bool Configure(bool enabled)
    {
        Configured = enabled;
        return true;
    }
    public double? Activity { get; set; } = 12.5;
    public NpuTelemetrySnapshot SampleNpu(bool resetBaseline, bool extended)
        => new(DeviceName!, Activity, 0.34, 1100);
    public double? GpuActivity { get; set; } = 36;
    public AcceleratorSample Sample(IReadOnlyList<ProcessRawSample> processes, bool resetBaseline = false)
        => new([], GpuActivity);
    public void Dispose() { }
}

public class AcceleratorTests
{
    [Fact]
    public void Counters_SumClientsTakeBusiestEngineAndSeparateNpu()
    {
        var calculator = new AcceleratorUsageCalculator();
        var row = new ProcessSnapshot { Pid = 5, ImageName = "demo" };
        void Sample(double timestamp, ulong value, long start = 5)
        {
            AcceleratorCounter a = new(5, false, "0/render", "a", value);
            calculator.Apply(timestamp, [new() { Pid = 5, ImageName = "demo", ProcessStart = start }],
                [a, a, new(5, false, "0/render", "b", value),
                    new(5, false, "1/video", "a", value), new(5, true, "2/compute", "a", value, 2)], [row]);
        }

        Sample(0, 1);
        Assert.Null(row.GpuUsagePercent);
        Sample(1, 200000001);
        Assert.Equal(40, row.GpuUsagePercent);
        Assert.Equal(40, row.Clone().GpuUsagePercent);
        Sample(2, 200000001);
        Assert.Equal(0, row.GpuUsagePercent);
        Sample(3, 1);
        Assert.Null(row.GpuUsagePercent);
        Sample(4, 100, 6);
        Assert.Null(row.GpuUsagePercent);
        Sample(5, 1900000100, 6);
        Assert.Equal(100, row.GpuUsagePercent);
    }

    [Fact]
    public void NativeCounterFormats_IdentifyDeviceProcessAndCapacity()
    {
        var counter = Assert.Single(LinuxAcceleratorProvider.Parse(22, "/dev/accel/accel0", true,
            ["drm-client-id: 45", "drm-engine-capacity-compute: 2", "drm-engine-compute: 500 ns", "drm-memory-vram: 400 KiB"]));
        Assert.Equal(new AcceleratorCounter(22, true, "/dev/accel/accel0/compute", "45", 500, 2), counter);

        const string instance = "pid_123_luid_0x00000000_0x0000abcd_phys_0_eng_1_engtype_Compute";
        var pdh = WindowsAcceleratorProvider.Parse(instance, 34, ["0x00000000_0x0000abcd"]);
        Assert.Equal(new AcceleratorCounter(123, true, "0x00000000_0x0000abcd_phys_0_eng_1", instance, 3400), pdh);
        Assert.False(WindowsAcceleratorProvider.Parse(instance, 34, [])!.Value.IsNpu);
    }

    [Fact]
    public void NpuResidency_WeightsControllersAndRejectsDiscontinuities()
    {
        var calculator = new NpuActivityCalculator();
        double? Sample(ulong first, ulong second, ulong total, bool reset = false)
            => calculator.Update(new Dictionary<string, NpuResidency>
                { ["ANE"] = new(first, total), ["ANE1"] = new(second, total * 2) }, reset);
        Assert.Null(Sample(0, 0, 100));
        Assert.Equal(0, Sample(0, 0, 200));
        Assert.Equal(25, Sample(50, 25, 300));
        Assert.Equal(100, Sample(150, 225, 400));
        Assert.Null(Sample(0, 0, 20));
        Assert.Null(Sample(0, 0, 20));
        Assert.Null(Sample(10, 10, 200, reset: true));
        Assert.Null(calculator.Update(new Dictionary<string, NpuResidency> { ["ANE"] = new(11, 300) }));
        Assert.Null(calculator.Update(new Dictionary<string, NpuResidency> { ["ANE"] = new(40, 301) }));
    }

    [Fact]
    public void NpuHistory_AdvancesIndependentlyOfProcessVisibilityAndKeepsGaps()
    {
        var provider = new FakeAccelerators();
        using var engine = new MonitoringEngine(new FakePlatformMonitorSuite { Accelerators = provider });
        var first = engine.Poll(false, false, false, false);
        Assert.Equal(12.5, first.Npu?.ActivityPercent);
        provider.Activity = null;
        var second = engine.Poll(true, false, false, false);
        Assert.True(double.IsNaN(second.NpuActivityHistory[1]));
        provider.Activity = 0;
        for (int i = 0; i < MonitoringEngine.HistoryCapacity; i++)
            second = engine.Poll(false, false, false, false);
        Assert.Equal(MonitoringEngine.HistoryCapacity, second.NpuActivityHistory.Count);
        Assert.All(second.NpuActivityHistory, v => Assert.Equal(0, v));
    }

    [Fact]
    public void GpuHistory_IsIndependentOfProcessesAndNpuAndPreservesGaps()
    {
        var provider = new FakeAccelerators();
        using var engine = new MonitoringEngine(new FakePlatformMonitorSuite { Accelerators = provider });
        var first = engine.Poll(false, false, false, false);
        Assert.Equal(36, first.GpuActivityPercent);
        Assert.Equal(12.5, first.Npu?.ActivityPercent);
        provider.GpuActivity = null;
        var second = engine.Poll(true, false, false, false);
        Assert.Null(second.GpuActivityPercent);
        Assert.True(double.IsNaN(second.GpuActivityHistory[1]));
        Assert.Equal(36, Assert.Single(first.GpuActivityHistory));
        provider.GpuActivity = 0;
        for (int i = 0; i < MonitoringEngine.HistoryCapacity; i++)
            second = engine.Poll(false, false, false, false);
        Assert.Equal(MonitoringEngine.HistoryCapacity, second.GpuActivityHistory.Count);
        Assert.All(second.GpuActivityHistory, v => Assert.Equal(0, v));
    }

    [Fact]
    public void LinuxGpu_UsesBusiestValidCardAndIgnoresConnectors()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            void Write(string name, string value)
            {
                var folder = root.CreateSubdirectory(name + "/device");
                File.WriteAllText(Path.Combine(folder.FullName, "gpu_busy_percent"), value);
            }
            Write("card0-HDMI-A-1", "99");
            Write("card1", "101");
            Assert.Null(LinuxAcceleratorProvider.ReadGpuActivity(root.FullName));
            Write("card0", "0");
            Assert.Equal(0, LinuxAcceleratorProvider.ReadGpuActivity(root.FullName));
            Write("card2", "36\n");
            Assert.Equal(36, LinuxAcceleratorProvider.ReadGpuActivity(root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsActivity_CombinesProcessesWithoutSummingParallelEngines(bool isNpu)
    {
        var provider = new WindowsAcceleratorProvider.EngineActivity();
        AcceleratorCounter[] Frame(ulong ns) =>
        [
            new(5, isNpu, "0/compute", "pid5", ns), new(7, isNpu, "0/compute", "pid7", ns),
            new(5, isNpu, "1/compute", "pid5_other", ns)
        ];
        Assert.Null(provider.Update(Frame(0), 0, false));
        Assert.Equal(50, provider.Update(Frame(250000000), Stopwatch.Frequency, false));
        Assert.Null(provider.Update(Frame(500000000), Stopwatch.Frequency * 2, true));
        Assert.Null(provider.Update([], Stopwatch.Frequency * 3, false));
    }

    [Fact]
    public void MacPower_ParsesOnlyNeuralPowerAndFrequency()
    {
        var output = "ANE 0 SW frequency: 700 MHz\nANE 1 SW frequency: 900 MHz\nANE 0 Power: 210 mW\nANE 1 Power: 130 mW";
        var value = MacNpuPowerClient.Parse(output);
        Assert.Equal(0.34, value.Watts);
        Assert.Equal(800, value.MHz);
        Assert.Equal(0.35, MacNpuPowerClient.Parse(output + "\nANE Power: 350 mW").Watts);
        Assert.Null(MacNpuPowerClient.Parse("Combined Power (CPU + GPU + ANE): 9000 mW").Watts);
        Assert.Equal(0, MacNpuPowerClient.Parse("ANE Power: 0 mW").Watts);
    }

    [Fact]
    public void VersionFour_RemovesOnlyNpuAndPreservesCustomLayout()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tm_migrate_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {"SchemaVersion":4, "WindowWidth":912,
                 "VisibleProcessColumns":["ImageName","UserName","NpuUsage","GpuUsage","CpuUsage"],
                 "ProcessesTable":{"Widths":{"NpuUsage":79,"GpuUsage":95},"SortColumn":"GpuUsage","Descending":true}}
                """);
            var service = new SettingsService(path);
            var settings = service.Load();
            Assert.Equal(5, settings.SchemaVersion);
            Assert.Equal(912, settings.WindowWidth);
            Assert.Equal([ProcessColumnId.ImageName, ProcessColumnId.UserName, ProcessColumnId.GpuUsage,
                ProcessColumnId.CpuUsage], settings.VisibleProcessColumns);
            Assert.Equal("GpuUsage", settings.ProcessesTable.SortColumn);
            Assert.Equal(95, settings.ProcessesTable.Widths["GpuUsage"]);
            Assert.False(settings.ExtendedNpuMonitoring);
            settings.ProcessesTable.SortColumn = "NpuUsage";
            service.Save(settings);
            Assert.Null(settings.ProcessesTable.SortColumn);
            Assert.DoesNotContain("NpuUsage", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void VersionThree_MigratesDefaultsAndPreservesHiddenCpu()
    {
        var settings = new TaskManagerSettings
        {
            SchemaVersion = 3,
            VisibleProcessColumns = [ProcessColumnId.ImageName, ProcessColumnId.UserName, ProcessColumnId.CpuUsage,
                ProcessColumnId.PrivateWorkingSet, ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive,
                ProcessColumnId.CommandLine, ProcessColumnId.Description]
        };
        settings.Normalize();
        Assert.Equal(TaskManagerSettings.CreateDefaultProcessColumns(), settings.VisibleProcessColumns);
        settings.SchemaVersion = 3;
        settings.VisibleProcessColumns = [ProcessColumnId.ImageName, ProcessColumnId.Pid];
        settings.Normalize();
        Assert.Equal([ProcessColumnId.ImageName, ProcessColumnId.GpuUsage,
            ProcessColumnId.Pid], settings.VisibleProcessColumns);
        settings.VisibleProcessColumns.Remove(ProcessColumnId.GpuUsage);
        settings.Normalize();
        Assert.DoesNotContain(ProcessColumnId.GpuUsage, settings.VisibleProcessColumns);
    }
}
