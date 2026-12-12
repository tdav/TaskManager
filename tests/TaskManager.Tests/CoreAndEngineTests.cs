using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using Xunit;

namespace TaskManager.Tests;

public sealed class CoreAndEngineTests
{
    [Fact]
    public void ProcessColumns_UsesAcceleratorsAndRequestedOrder()
    {
        Assert.Equal(34, ColumnDefinitions.ProcessColumns.Count);
        var defaults = ColumnDefinitions.ProcessColumns.Where(c => c.DefaultVisible).Select(c => c.Id).ToList();
        Assert.Equal([ProcessColumnId.ImageName, ProcessColumnId.CpuUsage, ProcessColumnId.GpuUsage,
            ProcessColumnId.PrivateWorkingSet, ProcessColumnId.NetworkSend,
            ProcessColumnId.NetworkReceive, ProcessColumnId.UserName, ProcessColumnId.CommandLine,
            ProcessColumnId.Description], defaults);
        Assert.Equal([ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive],
            defaults.Skip(defaults.IndexOf(ProcessColumnId.PrivateWorkingSet) + 1).Take(2));
        Assert.Contains(ProcessColumnId.ImageName, defaults);
        Assert.Contains(ProcessColumnId.UserName, defaults);
        Assert.Contains(ProcessColumnId.CpuUsage, defaults);
        Assert.Contains(ProcessColumnId.PrivateWorkingSet, defaults);
        Assert.Contains(ProcessColumnId.CommandLine, defaults);
        Assert.Contains(ProcessColumnId.Description, defaults);
        Assert.True(ColumnDefinitions.ProcessColumns.First(c => c.Id == ProcessColumnId.ImageName).IsPinned);
    }

    [Fact]
    public void ProcessNetworkColumns_MigrateOnceAndPreserveCustomOrder()
    {
        var settings = new TaskManagerSettings
        {
            SchemaVersion = 2,
            VisibleProcessColumns = [ProcessColumnId.ImageName, ProcessColumnId.Description, ProcessColumnId.CpuUsage, ProcessColumnId.CommandLine]
        };
        settings.Normalize();
        Assert.Equal([ProcessColumnId.ImageName, ProcessColumnId.Description, ProcessColumnId.CpuUsage,
            ProcessColumnId.GpuUsage, ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive, ProcessColumnId.CommandLine], settings.VisibleProcessColumns);

        settings.VisibleProcessColumns.Remove(ProcessColumnId.NetworkSend);
        settings.Normalize();
        Assert.DoesNotContain(ProcessColumnId.NetworkSend, settings.VisibleProcessColumns);
    }

    [Fact]
    public void ProcessNetworkRates_RejectMissingResetAndReusedPidSamples()
    {
        var rates = new ProcessNetworkRateCalculator();
        var counters = new Dictionary<int, ProcessNetworkCounter>();
        counters[7] = new(123, 1000, 2000);
        Assert.Empty(rates.Update(10, counters));
        counters[7] = new(123, 3048, 2512);
        Assert.Equal(new ProcessNetworkRate(1024, 256), rates.Update(12, counters)[7]);
        Assert.Equal(new ProcessNetworkRate(1024, 256), rates.Update(12, counters)[7]);
        Assert.Equal(new ProcessNetworkRate(0, 0), rates.Update(14, counters)[7]);
        counters[7] = new(124, 9000, 9000);
        Assert.Empty(rates.Update(16, counters));
        counters[7] = new(124, 10, 10);
        Assert.Empty(rates.Update(18, counters));
        Assert.Empty(rates.Update(20, new Dictionary<int, ProcessNetworkCounter>()));
        Assert.Empty(rates.Update(22, counters));
    }

    [Fact]
    public void ProcessSnapshot_NotifiesAndClonesWhenOnlyNetworkChanges()
    {
        var row = new ProcessSnapshot { Pid = 7, ImageName = "process" };
        var incoming = row.Clone();
        incoming.NetworkSendBytesPerSecond = 512;
        incoming.NetworkReceiveBytesPerSecond = 0;
        int notifications = 0;
        row.PropertyChanged += (_, _) => notifications++;
        row.UpdateFrom(incoming);
        Assert.True(notifications > 0);
        Assert.Equal(512, row.Clone().NetworkSendBytesPerSecond);
        Assert.Equal(0, row.Clone().NetworkReceiveBytesPerSecond);
    }

    [Fact]
    public void NetworkColumns_HasAll26Win7Columns_And4DefaultVisible()
    {
        Assert.Equal(26, ColumnDefinitions.NetworkColumns.Count);
        var defaults = ColumnDefinitions.NetworkColumns.Where(c => c.DefaultVisible).Select(c => c.Id).ToList();
        Assert.Equal(4, defaults.Count);
        Assert.Contains(NetworkColumnId.AdapterName, defaults);
        Assert.Contains(NetworkColumnId.NetworkUtilization, defaults);
        Assert.Contains(NetworkColumnId.LinkSpeed, defaults);
        Assert.Contains(NetworkColumnId.State, defaults);
        Assert.True(ColumnDefinitions.NetworkColumns.First(c => c.Id == NetworkColumnId.AdapterName).IsPinned);
    }

    [Fact]
    public void Wow64Process_AppendsStar32Suffix_LikeWindows7()
    {
        var p32 = new ProcessSnapshot { Pid = 100, ImageName = "chrome.exe", Is32BitOn64BitOs = true };
        var p64 = new ProcessSnapshot { Pid = 101, ImageName = "explorer.exe", Is32BitOn64BitOs = false };

        Assert.Equal("chrome.exe *32", p32.DisplayImageName);
        Assert.Equal("explorer.exe", p64.DisplayImageName);
    }

    [Fact]
    public async Task MonitoringEngine_ComputesDeltas_IdleProcess_MemoryModel_AndNetworkReset()
    {
        var fake = new FakePlatformMonitorSuite();
        var engine = new MonitoringEngine(fake);

        // Tick 1: baseline
        var snap1 = engine.Poll(showAllUsers: true, networkTabAlwaysActive: false, networkShowCumulativeData: false, isNetworkTabCurrentlyOpen: false);
        Assert.Empty(snap1.NetworkAdapters[0].History); // Tab not active yet (PDF p. 30)

        await Task.Delay(80, TestContext.Current.CancellationToken);
        fake.AdvanceTick();

        // Tick 2: open Networking tab -> history begins collecting & deltas populate
        var snap2 = engine.Poll(showAllUsers: true, networkTabAlwaysActive: false, networkShowCumulativeData: false, isNetworkTabCurrentlyOpen: true);
        Assert.Single(snap2.NetworkAdapters[0].History);

        var worker = snap2.Processes.First(p => p.Pid == 4200);
        Assert.Equal(2048 * 1024, worker.WorkingSetDeltaBytes);
        Assert.Equal(50, worker.PageFaultsDelta);
        Assert.Equal("wuauserv, bits", worker.HostedServicesSummary);

        var idle = snap2.Processes.First(p => p.Pid == 0);
        Assert.True(idle.IsSystemIdle);
        Assert.InRange(idle.CpuUsagePercent, 0.0, 100.0);

        // Windows 7 Physical Memory paradox equations (PDF pp. 26-27):
        // Standby=1941, Modified=59, Free=55, InUse=1967, Reserved=74 -> Total=4022, Cached=2000, Available=1996
        var perf = snap2.Performance;
        Assert.Equal(4022, perf.TotalPhysicalMb);
        Assert.Equal(perf.StandbyMb + perf.ModifiedMb, perf.CachedMb);
        Assert.Equal(perf.StandbyMb + perf.FreeMb, perf.AvailableMb);
        Assert.True(perf.CachedMb > perf.AvailableMb); // Modified (59) > Free (55) paradox reproduced!

        // Network session delta vs cumulative mode + Reset
        var netSession = snap2.NetworkAdapters[0];
        Assert.Equal(50_000, netSession.BytesReceived);
        Assert.Equal(50_000, netSession.BytesReceivedPerInterval);

        var snapCum = engine.Poll(showAllUsers: true, networkTabAlwaysActive: true, networkShowCumulativeData: true, isNetworkTabCurrentlyOpen: true);
        Assert.Equal(1_050_000, snapCum.NetworkAdapters[0].BytesReceived);

        engine.ResetNetworkCounters();
        var snapAfterReset = engine.Poll(showAllUsers: true, networkTabAlwaysActive: true, networkShowCumulativeData: false, isNetworkTabCurrentlyOpen: true);
        Assert.Equal(0, snapAfterReset.NetworkAdapters[0].BytesReceived);
    }

    [Fact]
    public void SettingsService_RoundTripsAndResetsToFactoryDefaults()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"tm_test_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(tempFile);
            var s = svc.Load();
            s.AlwaysOnTop = true;
            s.UpdateSpeed = UpdateSpeed.High;
            s.VisibleProcessColumns.Add(ProcessColumnId.GdiObjects);
            svc.Save(s);

            var reloaded = svc.Load();
            Assert.True(reloaded.AlwaysOnTop);
            Assert.Equal(UpdateSpeed.High, reloaded.UpdateSpeed);
            Assert.Contains(ProcessColumnId.GdiObjects, reloaded.VisibleProcessColumns);

            var reset = svc.ResetToFactoryDefaults();
            Assert.False(reset.AlwaysOnTop);
            Assert.Equal(UpdateSpeed.Normal, reset.UpdateSpeed);
            Assert.DoesNotContain(ProcessColumnId.GdiObjects, reset.VisibleProcessColumns);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

internal sealed class FakePlatformMonitorSuite : IPlatformMonitorSuite, IProcessProvider, IPerformanceProvider, IWindowProvider, IServiceProviderBackend, INetworkProvider, IUserSessionProvider
{
    public IProcessAcceleratorProvider? Accelerators { get; init; }
    public bool ShowEmptyApplicationsTab { get; init; } = true;
    public bool HasApplicationWindows { get; set; } = true;
    public IReadOnlyList<NetworkAdapterRawSample>? NetworkSamples { get; set; }
    public IReadOnlyList<ServiceInfo>? ServiceSamples { get; set; }
    private int _tick;

    public string PlatformName => "FakeTestOS";
    public IProcessProvider Processes => this;
    public IPerformanceProvider Performance => this;
    public IWindowProvider Windows => this;
    public IServiceProviderBackend Services => this;
    public INetworkProvider Network => this;
    public IUserSessionProvider Users => this;

    public bool IsElevated => true;
    public string CurrentUserName => "TestUser";

    public void AdvanceTick() => _tick++;

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers) =>
    [
        new ProcessRawSample
        {
            Pid = 0,
            ImageName = "System Idle Process",
            IsSystemIdle = true,
            IsCriticalSystemProcess = true,
            UserName = "SYSTEM"
        },
        new ProcessRawSample
        {
            Pid = 4200,
            ImageName = "svchost.exe",
            UserName = "SYSTEM",
            SessionId = 0,
            TotalCpuTime = TimeSpan.FromMilliseconds(100 + _tick * 25),
            WorkingSetBytes = (20_000 + _tick * 2048) * 1024L,
            PrivateWorkingSetBytes = 14_400 * 1024L,
            PageFaults = 1000 + _tick * 50,
            Handles = 320,
            Threads = 14,
            GdiObjects = 12,
            UserObjects = 8,
            IoReads = 10 + _tick,
            IoReadBytes = 4096 * (1 + _tick),
            Description = "Host Process for Windows Services"
        }
    ];

    public SystemPerformanceRawSample GetSystemPerformance() => new()
    {
        Cores =
        [
            new LogicalCoreRawTimes(0, 0, (ulong)(1000 + _tick * 80), (ulong)(100 + _tick * 5), (ulong)(200 + _tick * 15)),
            new LogicalCoreRawTimes(0, 1, (ulong)(1000 + _tick * 70), (ulong)(100 + _tick * 10), (ulong)(200 + _tick * 20))
        ],
        InstalledPhysicalMb = 4096,
        TotalPhysicalMb = 4022,
        InUseMb = 1967,
        ModifiedMb = 59,
        StandbyMb = 1941,
        FreeMb = 55,
        HardwareReservedMb = 74,
        CachedMb = 2000,
        AvailableMb = 1996,
        KernelPagedMb = 248,
        KernelNonPagedMb = 64,
        TotalHandles = 24500,
        TotalThreads = 980,
        TotalProcesses = 68,
        UpTime = TimeSpan.FromHours(14.5),
        CommitCurrentMb = 2150,
        CommitLimitMb = 8044
    };

    public IReadOnlyList<AppWindowInfo> GetApplicationWindows() => HasApplicationWindows
        ? [new AppWindowInfo(1001, "Document - Notepad", AppWindowStatus.Running, 4200, "notepad")]
        : [];

    public IReadOnlyList<ServiceInfo> GetServices() => ServiceSamples ??
    [
        new ServiceInfo("wuauserv", 4200, "Windows Update", ServiceRunStatus.Running, "netsvcs"),
        new ServiceInfo("bits", 4200, "Background Intelligent Transfer Service", ServiceRunStatus.Running, "netsvcs")
    ];

    public IReadOnlyList<NetworkAdapterRawSample> GetNetworkAdapters() => NetworkSamples ??
    [
        new NetworkAdapterRawSample
        {
            AdapterId = "eth0",
            AdapterName = "Local Area Connection",
            AdapterDescription = "Intel Gigabit Network Connection",
            LinkSpeedBitsPerSec = 1_000_000_000,
            IsOperational = true,
            StateText = "Operational",
            BytesReceived = 1_000_000 + _tick * 50_000,
            BytesSent = 500_000 + _tick * 20_000,
            UnicastsReceived = 1000 + _tick * 40,
            UnicastsSent = 600 + _tick * 15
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
