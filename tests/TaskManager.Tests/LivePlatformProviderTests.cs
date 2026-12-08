using TaskManager.App.Services;
using Xunit;

namespace TaskManager.Tests;

public sealed class LivePlatformProviderTests
{
    [Fact]
    public void CurrentOsPlatformProvider_ReadsRealProcesses_Performance_Services_Network_AndUsers()
    {
        var suite = PlatformMonitorFactory.CreateForCurrentOs();
        Assert.False(string.IsNullOrWhiteSpace(suite.PlatformName));

        // 1. Live Processes
        var procs = suite.Processes.GetProcesses(includeAllUsers: true);
        Assert.NotEmpty(procs);
        var self = procs.FirstOrDefault(p => p.Pid == Environment.ProcessId);
        Assert.NotNull(self);
        Assert.True(self!.WorkingSetBytes > 0);
        Assert.True(self.Threads >= 1);

        // Critical process protection must block terminating own PID or PID 0/1
        var killSelf = suite.Processes.TerminateProcess(Environment.ProcessId, killTree: false);
        Assert.False(killSelf.Success);
        Assert.True(killSelf.IsCriticalProcess);

        // 2. Live Performance (CPU per-core + 11 memory/system counters)
        var perf = suite.Performance.GetSystemPerformance();
        Assert.NotEmpty(perf.Cores);
        Assert.True(perf.TotalPhysicalMb > 256);
        Assert.True(perf.AvailableMb > 0);
        Assert.True(perf.TotalProcesses > 1);
        Assert.True(perf.UpTime > TimeSpan.Zero);

        // 3. Live Services, Network, Users, Affinity
        var services = suite.Services.GetServices();
        Assert.NotNull(services);

        var nets = suite.Network.GetNetworkAdapters();
        Assert.NotNull(nets);

        var users = suite.Users.GetUserSessions();
        Assert.NotEmpty(users);

        var aff = suite.Processes.GetAffinity(Environment.ProcessId);
        Assert.NotNull(aff);
        Assert.True(aff!.LogicalProcessorsInGroup >= 1);
    }
}
