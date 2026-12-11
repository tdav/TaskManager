using System.Net;
using System.Net.Sockets;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using TaskManager.Services;
using Xunit;

namespace TaskManager.Tests;

public sealed class LivePlatformProviderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MacProcessNetwork_MeasuresLoopbackTrafficInBothDirections(bool udp)
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var cancellation = TestContext.Current.CancellationToken;
        var suite = PlatformMonitorFactory.CreateForCurrentOs();
        using var collector = suite.ProcessNetwork!;
        var processes = suite.Processes.GetProcesses(includeAllUsers: true)
            .Where(p => p.Pid == Environment.ProcessId).ToArray();
        Assert.Single(processes);

        using var receiver = new Socket(AddressFamily.InterNetwork,
            udp ? SocketType.Dgram : SocketType.Stream, udp ? ProtocolType.Udp : ProtocolType.Tcp);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        if (!udp)
            receiver.Listen();
        using var sender = new Socket(AddressFamily.InterNetwork, receiver.SocketType, receiver.ProtocolType);
        await sender.ConnectAsync(receiver.LocalEndPoint!, cancellation);
        using var accepted = udp ? null : await receiver.AcceptAsync(cancellation);
        var sink = accepted ?? receiver;

        byte[] payload = new byte[4096];
        byte[] buffer = new byte[payload.Length];

        async Task TransferAsync()
        {
            int sent = await sender.SendAsync(payload, SocketFlags.None, cancellation);
            int received = 0;
            while (received < sent)
                received += await sink.ReceiveAsync(buffer.AsMemory(received), SocketFlags.None, cancellation);
        }

        // Establish the flows before taking the first counter snapshot.
        await TransferAsync();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var rates = new ProcessNetworkRateCalculator();
        ProcessNetworkSample before;
        do
        {
            before = collector.Sample(processes);
            if (before.Counters?.ContainsKey(Environment.ProcessId) == true)
                break;
            await Task.Delay(150, cancellation);
        }
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(8));
        Assert.Equal(ProcessNetworkState.Available, before.State);
        Assert.Contains(Environment.ProcessId, before.Counters!);
        rates.Update(before.Timestamp, before.Counters!);

        for (int i = 0; i < 24; i++)
            await TransferAsync();
        sender.Close();
        accepted?.Close();
        receiver.Close();

        ProcessNetworkRate measured = default;
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(8))
        {
            var after = collector.Sample(processes);
            if (after.State == ProcessNetworkState.Available)
            {
                rates.Update(after.Timestamp, after.Counters!).TryGetValue(Environment.ProcessId, out measured);
                if (measured.SentBytesPerSecond > 0 && measured.ReceivedBytesPerSecond > 0)
                    break;
            }
            await Task.Delay(150, cancellation);
        }

        Assert.True(measured.SentBytesPerSecond > 0);
        Assert.True(measured.ReceivedBytesPerSecond > 0);
    }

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
