using System.Diagnostics;
using System.Runtime.InteropServices;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class MonitoringEngine : IDisposable
{
    public const int HistoryCapacity = 180;

    private readonly IPlatformMonitorSuite _platform;
    private readonly Lock _sync = new();

    private long _lastPollTimestampTicks;
    private long _nextCreationOrder = 1;

    private readonly Dictionary<int, PrevProcessState> _prevProcesses = new();
    private readonly Dictionary<int, LogicalCoreRawTimes> _prevCores = new();
    private readonly Dictionary<string, PrevNetworkState> _prevNetworks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NetworkAdapterRawSample> _networkBaselines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<NetworkGraphPoint>> _networkHistories = new(StringComparer.Ordinal);

    private readonly List<double> _cpuTotalHistory = new(HistoryCapacity);
    private readonly List<double> _cpuKernelHistory = new(HistoryCapacity);
    private readonly List<List<double>> _perCoreTotalHistory = [];
    private readonly List<List<double>> _perCoreKernelHistory = [];
    private readonly List<double> _memPercentHistory = new(HistoryCapacity);
    private readonly List<long> _memMbHistory = new(HistoryCapacity);

    private readonly List<double> _gpuHistory = new(HistoryCapacity);
    private readonly List<double> _npuHistory = new(HistoryCapacity);
    private bool _resetNpu = true;
    private bool _networkCollectionActivated;
    private bool _disposed;
    private readonly AcceleratorUsageCalculator _acceleratorUsage = new();
    private readonly ProcessNetworkRateCalculator _processNetworkRates = new();

    public MonitoringEngine(IPlatformMonitorSuite platform)
    {
        _platform = platform;
    }

    public IPlatformMonitorSuite Platform => _platform;

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _platform.ProcessNetwork?.Dispose();
            _platform.Accelerators?.Dispose();
        }
    }

    public static int GetIntervalMilliseconds(UpdateSpeed speed) => speed switch
    {
        UpdateSpeed.High => 500,
        UpdateSpeed.Normal => 2000,
        UpdateSpeed.Low => 4000,
        UpdateSpeed.Paused => 0,
        _ => 2000
    };

    public void ActivateNetworkTab()
    {
        lock (_sync)
        {
            _networkCollectionActivated = true;
        }
    }

    public void ResetNetworkCounters()
    {
        lock (_sync)
        {
            _networkBaselines.Clear();
            _prevNetworks.Clear();
            _networkHistories.Clear();
        }
    }

    public MonitoringTickSnapshot Poll(
        bool showAllUsers,
        bool networkTabAlwaysActive,
        bool networkShowCumulativeData,
        bool isNetworkTabCurrentlyOpen,
        bool extendedNpuMonitoring = false,
        bool resetAcceleratorBaseline = false)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var nowTicks = Stopwatch.GetTimestamp();
            double elapsedSeconds = _lastPollTimestampTicks == 0
                ? 0.0
                : (double)(nowTicks - _lastPollTimestampTicks) / Stopwatch.Frequency;
            _lastPollTimestampTicks = nowTicks;

            if (networkTabAlwaysActive || isNetworkTabCurrentlyOpen)
                _networkCollectionActivated = true;

            // 1. Performance (CPU per-core + Memory 11 metrics)
            var rawPerf = _platform.Performance.GetSystemPerformance();
            var perfSnapshot = ComputePerformanceSnapshot(rawPerf);

            // 2. Services (also used to enrich hosted service summary on Processes)
            var services = _platform.Services.GetServices();
            var servicesByPid = services
                .Where(s => s.Pid is > 0 && s.Status == ServiceRunStatus.Running)
                .GroupBy(s => s.Pid!.Value)
                .ToDictionary(
                    g => g.Key,
                    g => string.Join(", ", g.Select(x => x.Name).Take(8)));

            // 3. Processes (metrics + deltas + System Idle Process PID 0)
            var rawProcs = _platform.Processes.GetProcesses(showAllUsers);
            var processes = ComputeProcessSnapshots(
                rawProcs,
                elapsedSeconds,
                Math.Max(1, perfSnapshot.Cores.Count),
                perfSnapshot.TotalCpuPercent,
                servicesByPid);
            ApplyProcessNetwork(rawProcs, processes);
            double? gpu = null;
            if (_platform.Accelerators is { } accelerators)
            {
                try
                {
                    if (resetAcceleratorBaseline) _acceleratorUsage.Reset();
                    var sample = accelerators.Sample(rawProcs, resetAcceleratorBaseline);
                    if (sample.GpuActivityPercent is >= 0 and <= 100) gpu = sample.GpuActivityPercent;
                    _acceleratorUsage.Apply(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency,
                        rawProcs, sample.Counters, processes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException
                    or DllNotFoundException or EntryPointNotFoundException)
                {
                    _acceleratorUsage.Reset();
                }
            }

            AppendHistory(_gpuHistory, gpu ?? double.NaN);
            var npu = ReadNpu(resetAcceleratorBaseline, extendedNpuMonitoring);

            // 4. Applications (user taskbar windows)
            var apps = _platform.Windows.GetApplicationWindows();

            // 5. Networking (all 26 columns)
            var rawNets = _platform.Network.GetNetworkAdapters();
            var netSnapshots = ComputeNetworkSnapshots(
                rawNets,
                elapsedSeconds,
                networkShowCumulativeData,
                _networkCollectionActivated);

            // 6. Users
            var users = _platform.Users.GetUserSessions();

            return new MonitoringTickSnapshot
            {
                Timestamp = DateTimeOffset.Now,
                Applications = apps,
                Processes = processes,
                Services = services,
                Performance = perfSnapshot,
                GpuActivityPercent = gpu,
                GpuActivityHistory = _gpuHistory.ToArray(),
                Npu = npu,
                NpuActivityHistory = _npuHistory.ToArray(),
                NetworkAdapters = netSnapshots,
                Users = users,
                CpuTotalHistory = _cpuTotalHistory.ToArray(),
                CpuKernelHistory = _cpuKernelHistory.ToArray(),
                PerCoreTotalHistory = _perCoreTotalHistory.Select(l => (IReadOnlyList<double>)l.ToArray()).ToArray(),
                PerCoreKernelHistory = _perCoreKernelHistory.Select(l => (IReadOnlyList<double>)l.ToArray()).ToArray(),
                MemoryUsedPercentHistory = _memPercentHistory.ToArray(),
                MemoryUsedMbHistory = _memMbHistory.ToArray()
            };
        }
    }

    private NpuTelemetrySnapshot? ReadNpu(bool reset, bool extended)
    {
        if (_platform.Npu is not { DeviceName: { } name } provider) return null;
        NpuTelemetrySnapshot sample;
        try
        {
            sample = provider.SampleNpu(reset || _resetNpu, extended);
            _resetNpu = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException
            or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _resetNpu = true;
            sample = new(name, null);
        }
        AppendHistory(_npuHistory, sample.ActivityPercent ?? double.NaN);
        return sample;
    }

    private SystemPerformanceSnapshot ComputePerformanceSnapshot(SystemPerformanceRawSample raw)
    {
        var coreLoads = new List<LogicalCoreLoad>(raw.Cores.Count);
        double sumTotal = 0;
        double sumKernel = 0;

        for (int i = 0; i < raw.Cores.Count; i++)
        {
            var c = raw.Cores[i];
            int key = (c.ProcessorGroup << 16) | c.CoreIndex;
            double totalPct = 0;
            double kernelPct = 0;

            if (_prevCores.TryGetValue(key, out var prev))
            {
                ulong dIdle = c.IdleTicks >= prev.IdleTicks ? c.IdleTicks - prev.IdleTicks : 0;
                ulong dKernel = c.KernelBusyTicks >= prev.KernelBusyTicks ? c.KernelBusyTicks - prev.KernelBusyTicks : 0;
                ulong dUser = c.UserBusyTicks >= prev.UserBusyTicks ? c.UserBusyTicks - prev.UserBusyTicks : 0;
                ulong dAll = dIdle + dKernel + dUser;
                if (dAll > 0)
                {
                    kernelPct = Math.Clamp((double)dKernel / dAll * 100.0, 0.0, 100.0);
                    totalPct = Math.Clamp((double)(dKernel + dUser) / dAll * 100.0, 0.0, 100.0);
                }
            }

            _prevCores[key] = c;
            coreLoads.Add(new LogicalCoreLoad(c.ProcessorGroup, c.CoreIndex, totalPct, kernelPct));
            sumTotal += totalPct;
            sumKernel += kernelPct;

            while (_perCoreTotalHistory.Count <= i)
            {
                _perCoreTotalHistory.Add(new List<double>(HistoryCapacity));
                _perCoreKernelHistory.Add(new List<double>(HistoryCapacity));
            }
            AppendHistory(_perCoreTotalHistory[i], totalPct);
            AppendHistory(_perCoreKernelHistory[i], kernelPct);
        }

        double avgTotal = coreLoads.Count > 0 ? sumTotal / coreLoads.Count : 0.0;
        double avgKernel = coreLoads.Count > 0 ? sumKernel / coreLoads.Count : 0.0;

        AppendHistory(_cpuTotalHistory, avgTotal);
        AppendHistory(_cpuKernelHistory, avgKernel);

        var snap = new SystemPerformanceSnapshot
        {
            TotalCpuPercent = avgTotal,
            KernelCpuPercent = avgKernel,
            Cores = coreLoads,
            InstalledPhysicalMb = raw.InstalledPhysicalMb > 0 ? raw.InstalledPhysicalMb : raw.TotalPhysicalMb,
            TotalPhysicalMb = raw.TotalPhysicalMb,
            CachedMb = raw.CachedMb,
            AvailableMb = raw.AvailableMb,
            FreeMb = raw.FreeMb,
            InUseMb = raw.InUseMb,
            ModifiedMb = raw.ModifiedMb,
            StandbyMb = raw.StandbyMb,
            HardwareReservedMb = raw.HardwareReservedMb,
            KernelPagedMb = raw.KernelPagedMb,
            KernelNonPagedMb = raw.KernelNonPagedMb,
            TotalHandles = raw.TotalHandles,
            TotalThreads = raw.TotalThreads,
            TotalProcesses = raw.TotalProcesses,
            UpTime = raw.UpTime,
            CommitCurrentMb = raw.CommitCurrentMb,
            CommitLimitMb = raw.CommitLimitMb
        };

        AppendHistory(_memPercentHistory, snap.PhysicalMemoryUsedPercent);
        AppendHistory(_memMbHistory, snap.PhysicalUsedMb);
        return snap;
    }

    private void ApplyProcessNetwork(
        IReadOnlyList<ProcessRawSample> raw, IReadOnlyList<ProcessSnapshot> processes)
    {
        var sample = _platform.ProcessNetwork?.Sample(raw) ?? new(ProcessNetworkState.Unsupported);
        IReadOnlyDictionary<int, ProcessNetworkRate>? rates = null;
        if (sample.State == ProcessNetworkState.Available && sample.Counters is not null)
            rates = _processNetworkRates.Update(sample.Timestamp, sample.Counters);
        else
            _processNetworkRates.Reset();

        foreach (var process in processes)
        {
            process.NetworkState = sample.State;
            if (rates is not null && rates.TryGetValue(process.Pid, out var rate))
            {
                process.NetworkSendBytesPerSecond = rate.SentBytesPerSecond;
                process.NetworkReceiveBytesPerSecond = rate.ReceivedBytesPerSecond;
            }
        }
    }

    private List<ProcessSnapshot> ComputeProcessSnapshots(
        IReadOnlyList<ProcessRawSample> rawList,
        double elapsedSeconds,
        int logicalCpuCount,
        double systemTotalCpuPercent,
        Dictionary<int, string> servicesByPid)
    {
        var activePids = new HashSet<int>(rawList.Count + 1);
        var result = new List<ProcessSnapshot>(rawList.Count + 1);
        bool hasIdleProcess = false;

        foreach (var raw in rawList)
        {
            activePids.Add(raw.Pid);
            if (raw.IsSystemIdle || raw.Pid == 0)
                hasIdleProcess = true;

            double cpuPct = 0.0;
            long wsDelta = 0;
            long pfDelta = 0;
            long diskBps = 0;
            long creationOrder;

            if (_prevProcesses.TryGetValue(raw.Pid, out var prev) &&
                string.Equals(prev.ImageName, raw.ImageName, StringComparison.OrdinalIgnoreCase))
            {
                creationOrder = prev.CreationOrder;
                wsDelta = raw.WorkingSetBytes - prev.WorkingSetBytes;
                pfDelta = Math.Max(0, raw.PageFaults - prev.PageFaults);

                if (elapsedSeconds > 0.02)
                {
                    if (raw.IsSystemIdle || raw.Pid == 0)
                    {
                        cpuPct = Math.Clamp(100.0 - systemTotalCpuPercent, 0.0, 100.0);
                    }
                    else
                    {
                        var cpuDeltaSec = (raw.TotalCpuTime - prev.TotalCpuTime).TotalSeconds;
                        if (cpuDeltaSec > 0)
                        {
                            cpuPct = Math.Clamp(
                                cpuDeltaSec / (elapsedSeconds * logicalCpuCount) * 100.0,
                                0.0,
                                100.0);
                        }
                    }

                    long ioBytesNow = raw.IoReadBytes + raw.IoWriteBytes;
                    long ioBytesPrev = prev.IoReadBytes + prev.IoWriteBytes;
                    if (ioBytesNow >= ioBytesPrev)
                        diskBps = (long)((ioBytesNow - ioBytesPrev) / elapsedSeconds);
                }
            }
            else
            {
                creationOrder = raw.Pid == 0 ? 0 : _nextCreationOrder++;
                if (raw.IsSystemIdle || raw.Pid == 0)
                    cpuPct = Math.Clamp(100.0 - systemTotalCpuPercent, 0.0, 100.0);
            }

            _prevProcesses[raw.Pid] = new PrevProcessState(
                raw.ImageName,
                creationOrder,
                raw.TotalCpuTime,
                raw.WorkingSetBytes,
                raw.PageFaults,
                raw.IoReadBytes,
                raw.IoWriteBytes);

            servicesByPid.TryGetValue(raw.Pid, out var hostedServices);

            result.Add(new ProcessSnapshot
            {
                Pid = raw.Pid,
                ParentPid = raw.ParentPid,
                ImageName = raw.ImageName,
                Is32BitOn64BitOs = raw.Is32BitOn64BitOs,
                IsSystemIdle = raw.IsSystemIdle || raw.Pid == 0,
                IsCriticalSystemProcess = raw.IsCriticalSystemProcess,
                CreationOrder = creationOrder,
                UserName = raw.UserName,
                SessionId = raw.SessionId,
                CpuUsagePercent = cpuPct,
                CpuTime = raw.TotalCpuTime,
                BasePriority = raw.BasePriority,
                WorkingSetBytes = raw.WorkingSetBytes,
                PeakWorkingSetBytes = Math.Max(raw.PeakWorkingSetBytes, raw.WorkingSetBytes),
                WorkingSetDeltaBytes = wsDelta,
                PrivateWorkingSetBytes = raw.PrivateWorkingSetBytes,
                CommitSizeBytes = raw.CommitSizeBytes,
                PagedPoolBytes = raw.PagedPoolBytes,
                NonPagedPoolBytes = raw.NonPagedPoolBytes,
                PageFaults = raw.PageFaults,
                PageFaultsDelta = pfDelta,
                Handles = raw.Handles,
                Threads = raw.Threads,
                UserObjects = raw.UserObjects,
                GdiObjects = raw.GdiObjects,
                IoReads = raw.IoReads,
                IoWrites = raw.IoWrites,
                IoOther = raw.IoOther,
                IoReadBytes = raw.IoReadBytes,
                IoWriteBytes = raw.IoWriteBytes,
                IoOtherBytes = raw.IoOtherBytes,
                IoDiskBytesPerSec = diskBps,
                ImagePathName = raw.ImagePathName,
                CommandLine = raw.CommandLine,
                UacVirtualization = raw.UacVirtualization,
                Description = raw.Description,
                Dep = raw.Dep,
                HostedServicesSummary = hostedServices ?? string.Empty
            });
        }

        // Synthesize Windows 7 canonical "System Idle Process" (PID 0) when showAllUsers is active on Unix
        if (!hasIdleProcess && rawList.Count > 0)
        {
            double idlePct = Math.Clamp(100.0 - systemTotalCpuPercent, 0.0, 100.0);
            result.Insert(0, new ProcessSnapshot
            {
                Pid = 0,
                ParentPid = 0,
                ImageName = "System Idle Process",
                IsSystemIdle = true,
                IsCriticalSystemProcess = true,
                CreationOrder = 0,
                UserName = OperatingSystem.IsWindows() ? "SYSTEM" : "root",
                SessionId = 0,
                CpuUsagePercent = idlePct,
                CpuTime = TimeSpan.Zero,
                BasePriority = ProcessPriorityLevel.Low,
                Threads = logicalCpuCount,
                Description = "Процент времени бездействия процессора"
            });
        }

        // Clean up exited processes from delta cache
        if (_prevProcesses.Count > activePids.Count + 32)
        {
            var stale = _prevProcesses.Keys.Where(k => !activePids.Contains(k)).ToList();
            foreach (var k in stale)
                _prevProcesses.Remove(k);
        }

        return result;
    }

    private List<NetworkAdapterSnapshot> ComputeNetworkSnapshots(
        IReadOnlyList<NetworkAdapterRawSample> rawAdapters,
        double elapsedSeconds,
        bool showCumulativeData,
        bool collectHistory)
    {
        var result = new List<NetworkAdapterSnapshot>(rawAdapters.Count);

        foreach (var raw in rawAdapters)
        {
            if (!_networkBaselines.TryGetValue(raw.AdapterId, out var baseline))
            {
                baseline = raw;
                _networkBaselines[raw.AdapterId] = baseline;
            }

            long dBytesSent = 0, dBytesRecv = 0;
            long dUniSent = 0, dUniRecv = 0;
            long dNonUniSent = 0, dNonUniRecv = 0;

            if (_prevNetworks.TryGetValue(raw.AdapterId, out var prev))
            {
                dBytesSent = Math.Max(0, raw.BytesSent - prev.BytesSent);
                dBytesRecv = Math.Max(0, raw.BytesReceived - prev.BytesReceived);
                dUniSent = Math.Max(0, raw.UnicastsSent - prev.UnicastsSent);
                dUniRecv = Math.Max(0, raw.UnicastsReceived - prev.UnicastsReceived);
                dNonUniSent = Math.Max(0, raw.NonUnicastsSent - prev.NonUnicastsSent);
                dNonUniRecv = Math.Max(0, raw.NonUnicastsReceived - prev.NonUnicastsReceived);
            }

            _prevNetworks[raw.AdapterId] = new PrevNetworkState(
                raw.BytesSent,
                raw.BytesReceived,
                raw.UnicastsSent,
                raw.UnicastsReceived,
                raw.NonUnicastsSent,
                raw.NonUnicastsReceived);

            double sentPct = 0, recvPct = 0, totalPct = 0;
            long sentBps = 0, recvBps = 0, totalBps = 0;

            if (elapsedSeconds > 0.02)
            {
                sentBps = (long)(dBytesSent / elapsedSeconds);
                recvBps = (long)(dBytesRecv / elapsedSeconds);
                totalBps = sentBps + recvBps;

                if (raw.LinkSpeedBitsPerSec > 0)
                {
                    sentPct = Math.Clamp(sentBps * 8.0 / raw.LinkSpeedBitsPerSec * 100.0, 0.0, 100.0);
                    recvPct = Math.Clamp(recvBps * 8.0 / raw.LinkSpeedBitsPerSec * 100.0, 0.0, 100.0);
                    totalPct = Math.Clamp(totalBps * 8.0 / raw.LinkSpeedBitsPerSec * 100.0, 0.0, 100.0);
                }
            }

            if (!_networkHistories.TryGetValue(raw.AdapterId, out var hist))
            {
                hist = new List<NetworkGraphPoint>(HistoryCapacity);
                _networkHistories[raw.AdapterId] = hist;
            }

            if (collectHistory)
            {
                AppendHistory(hist, new NetworkGraphPoint(totalPct, sentPct, recvPct, totalBps, sentBps, recvBps));
            }

            long accBytesSent = showCumulativeData ? raw.BytesSent : Math.Max(0, raw.BytesSent - baseline.BytesSent);
            long accBytesRecv = showCumulativeData ? raw.BytesReceived : Math.Max(0, raw.BytesReceived - baseline.BytesReceived);
            long accUniSent = showCumulativeData ? raw.UnicastsSent : Math.Max(0, raw.UnicastsSent - baseline.UnicastsSent);
            long accUniRecv = showCumulativeData ? raw.UnicastsReceived : Math.Max(0, raw.UnicastsReceived - baseline.UnicastsReceived);
            long accNonUniSent = showCumulativeData ? raw.NonUnicastsSent : Math.Max(0, raw.NonUnicastsSent - baseline.NonUnicastsSent);
            long accNonUniRecv = showCumulativeData ? raw.NonUnicastsReceived : Math.Max(0, raw.NonUnicastsReceived - baseline.NonUnicastsReceived);

            result.Add(new NetworkAdapterSnapshot
            {
                AdapterId = raw.AdapterId,
                AdapterName = raw.AdapterName,
                AdapterDescription = raw.AdapterDescription,
                NetworkUtilizationPercent = totalPct,
                LinkSpeedBitsPerSec = raw.LinkSpeedBitsPerSec,
                IsOperational = raw.IsOperational,
                StateText = raw.StateText,
                BytesSentThroughputPercent = sentPct,
                BytesReceivedThroughputPercent = recvPct,
                BytesThroughputPercent = totalPct,
                BytesSent = accBytesSent,
                BytesReceived = accBytesRecv,
                BytesSentPerInterval = dBytesSent,
                BytesReceivedPerInterval = dBytesRecv,
                UnicastsSent = accUniSent,
                UnicastsReceived = accUniRecv,
                UnicastsSentPerInterval = dUniSent,
                UnicastsReceivedPerInterval = dUniRecv,
                NonUnicastsSent = accNonUniSent,
                NonUnicastsReceived = accNonUniRecv,
                NonUnicastsSentPerInterval = dNonUniSent,
                NonUnicastsReceivedPerInterval = dNonUniRecv,
                CurrentBytesPerSecond = totalBps,
                History = hist.ToArray()
            });
        }

        return result;
    }

    private static void AppendHistory<T>(List<T> buffer, T value)
    {
        if (buffer.Count >= HistoryCapacity)
            buffer.RemoveAt(0);
        buffer.Add(value);
    }

    private readonly record struct PrevProcessState(
        string ImageName,
        long CreationOrder,
        TimeSpan TotalCpuTime,
        long WorkingSetBytes,
        long PageFaults,
        long IoReadBytes,
        long IoWriteBytes);

    private readonly record struct PrevNetworkState(
        long BytesSent,
        long BytesReceived,
        long UnicastsSent,
        long UnicastsReceived,
        long NonUnicastsSent,
        long NonUnicastsReceived);
}
