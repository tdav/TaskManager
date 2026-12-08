namespace TaskManager.Core.Models;

public sealed record OperationResult(
    bool Success,
    string Message,
    bool RequiresElevation = false,
    bool IsCriticalProcess = false);

public sealed record AppWindowInfo(
    nint WindowHandle,
    string TaskTitle,
    AppWindowStatus Status,
    int OwnerPid,
    string ProcessName);

public sealed class ProcessRawSample
{
    public required int Pid { get; init; }
    public int ParentPid { get; init; }
    public required string ImageName { get; init; }
    public bool Is32BitOn64BitOs { get; init; }
    public bool IsSystemIdle { get; init; }
    public bool IsCriticalSystemProcess { get; init; }
    public string UserName { get; init; } = string.Empty;
    public int SessionId { get; init; }
    public TimeSpan TotalCpuTime { get; init; }
    public ProcessPriorityLevel BasePriority { get; init; } = ProcessPriorityLevel.Normal;
    public long WorkingSetBytes { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public long PrivateWorkingSetBytes { get; init; }
    public long CommitSizeBytes { get; init; }
    public long PagedPoolBytes { get; init; }
    public long NonPagedPoolBytes { get; init; }
    public long PageFaults { get; init; }
    public int Handles { get; init; }
    public int Threads { get; init; }
    public int? UserObjects { get; init; }
    public int? GdiObjects { get; init; }
    public long IoReads { get; init; }
    public long IoWrites { get; init; }
    public long IoOther { get; init; }
    public long IoReadBytes { get; init; }
    public long IoWriteBytes { get; init; }
    public long IoOtherBytes { get; init; }
    public string ImagePathName { get; init; } = string.Empty;
    public string CommandLine { get; init; } = string.Empty;
    public UacVirtualizationState UacVirtualization { get; init; } = UacVirtualizationState.NotApplicable;
    public string Description { get; init; } = string.Empty;
    public DepState Dep { get; init; } = DepState.NotApplicable;
}

public sealed class ProcessSnapshot
{
    public required int Pid { get; init; }
    public int ParentPid { get; init; }
    public required string ImageName { get; init; }
    public bool Is32BitOn64BitOs { get; init; }
    public bool IsSystemIdle { get; init; }
    public bool IsCriticalSystemProcess { get; init; }
    public long CreationOrder { get; init; }

    /// <summary>
    /// Image name with Windows 7 WOW64 "*32" suffix when running 32-bit process on 64-bit OS.
    /// </summary>
    public string DisplayImageName => Is32BitOn64BitOs ? $"{ImageName} *32" : ImageName;

    public string UserName { get; init; } = string.Empty;
    public int SessionId { get; init; }
    public double CpuUsagePercent { get; init; }
    public int CpuUsageRounded => (int)Math.Clamp(Math.Round(CpuUsagePercent), 0, 99);
    public TimeSpan CpuTime { get; init; }
    public ProcessPriorityLevel BasePriority { get; init; } = ProcessPriorityLevel.Normal;

    public long WorkingSetBytes { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public long WorkingSetDeltaBytes { get; init; }
    public long PrivateWorkingSetBytes { get; init; }
    public long CommitSizeBytes { get; init; }
    public long PagedPoolBytes { get; init; }
    public long NonPagedPoolBytes { get; init; }
    public long PageFaults { get; init; }
    public long PageFaultsDelta { get; init; }

    public int Handles { get; init; }
    public int Threads { get; init; }
    public int? UserObjects { get; init; }
    public int? GdiObjects { get; init; }

    public long IoReads { get; init; }
    public long IoWrites { get; init; }
    public long IoOther { get; init; }
    public long IoReadBytes { get; init; }
    public long IoWriteBytes { get; init; }
    public long IoOtherBytes { get; init; }
    public long IoDiskBytesPerSec { get; init; }

    public string ImagePathName { get; init; } = string.Empty;
    public string CommandLine { get; init; } = string.Empty;
    public UacVirtualizationState UacVirtualization { get; init; } = UacVirtualizationState.NotApplicable;
    public string Description { get; init; } = string.Empty;
    public DepState Dep { get; init; } = DepState.NotApplicable;
    public string HostedServicesSummary { get; init; } = string.Empty;
}

public sealed record ServiceInfo(
    string Name,
    int? Pid,
    string Description,
    ServiceRunStatus Status,
    string Group,
    bool IsDisabled = false);

public sealed record LogicalCoreRawTimes(
    int ProcessorGroup,
    int CoreIndex,
    ulong IdleTicks,
    ulong KernelBusyTicks,
    ulong UserBusyTicks);

public sealed record LogicalCoreLoad(
    int ProcessorGroup,
    int CoreIndex,
    double TotalPercent,
    double KernelPercent);

public sealed class SystemPerformanceRawSample
{
    public required IReadOnlyList<LogicalCoreRawTimes> Cores { get; init; }

    // Physical memory (MB) - PDF pp. 25-28
    public long InstalledPhysicalMb { get; init; }
    public long TotalPhysicalMb { get; init; }
    public long CachedMb { get; init; }
    public long AvailableMb { get; init; }
    public long FreeMb { get; init; }

    // 5 non-overlapping Resource Monitor segments (PDF p. 27)
    public long InUseMb { get; init; }
    public long ModifiedMb { get; init; }
    public long StandbyMb { get; init; }
    public long HardwareReservedMb { get; init; }

    // Kernel memory (MB)
    public long KernelPagedMb { get; init; }
    public long KernelNonPagedMb { get; init; }

    // System counters (PDF p. 29)
    public long TotalHandles { get; init; }
    public int TotalThreads { get; init; }
    public int TotalProcesses { get; init; }
    public TimeSpan UpTime { get; init; }
    public long CommitCurrentMb { get; init; }
    public long CommitLimitMb { get; init; }
}

public sealed class SystemPerformanceSnapshot
{
    public double TotalCpuPercent { get; init; }
    public double KernelCpuPercent { get; init; }
    public required IReadOnlyList<LogicalCoreLoad> Cores { get; init; }

    public long InstalledPhysicalMb { get; init; }
    public long TotalPhysicalMb { get; init; }
    public long CachedMb { get; init; }
    public long AvailableMb { get; init; }
    public long FreeMb { get; init; }

    public long InUseMb { get; init; }
    public long ModifiedMb { get; init; }
    public long StandbyMb { get; init; }
    public long HardwareReservedMb { get; init; }

    /// <summary>
    /// Physical memory usage in MB matching Windows 7 Performance graph ("In Use" = Total - Available).
    /// </summary>
    public long PhysicalUsedMb => Math.Max(0, TotalPhysicalMb - AvailableMb);

    public double PhysicalMemoryUsedPercent =>
        TotalPhysicalMb > 0 ? Math.Clamp((double)PhysicalUsedMb / TotalPhysicalMb * 100.0, 0.0, 100.0) : 0.0;

    public long KernelPagedMb { get; init; }
    public long KernelNonPagedMb { get; init; }

    public long TotalHandles { get; init; }
    public int TotalThreads { get; init; }
    public int TotalProcesses { get; init; }
    public TimeSpan UpTime { get; init; }
    public long CommitCurrentMb { get; init; }
    public long CommitLimitMb { get; init; }
}

public sealed class NetworkAdapterRawSample
{
    public required string AdapterId { get; init; }
    public required string AdapterName { get; init; }
    public string AdapterDescription { get; init; } = string.Empty;
    public long LinkSpeedBitsPerSec { get; init; }
    public bool IsOperational { get; init; }
    public string StateText { get; init; } = string.Empty;

    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
    public long UnicastsSent { get; init; }
    public long UnicastsReceived { get; init; }
    public long NonUnicastsSent { get; init; }
    public long NonUnicastsReceived { get; init; }
}

public sealed record NetworkGraphPoint(
    double TotalPercent,
    double SentPercent,
    double ReceivedPercent,
    long TotalBytesPerSec,
    long SentBytesPerSec,
    long ReceivedBytesPerSec);

public sealed class NetworkAdapterSnapshot
{
    public required string AdapterId { get; init; }
    public required string AdapterName { get; init; }
    public string AdapterDescription { get; init; } = string.Empty;
    public double NetworkUtilizationPercent { get; init; }
    public long LinkSpeedBitsPerSec { get; init; }
    public bool IsOperational { get; init; }
    public string StateText { get; init; } = string.Empty;

    public double BytesSentThroughputPercent { get; init; }
    public double BytesReceivedThroughputPercent { get; init; }
    public double BytesThroughputPercent { get; init; }

    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
    public long BytesTotal => BytesSent + BytesReceived;

    public long BytesSentPerInterval { get; init; }
    public long BytesReceivedPerInterval { get; init; }
    public long BytesPerInterval => BytesSentPerInterval + BytesReceivedPerInterval;

    public long UnicastsSent { get; init; }
    public long UnicastsReceived { get; init; }
    public long UnicastsTotal => UnicastsSent + UnicastsReceived;

    public long UnicastsSentPerInterval { get; init; }
    public long UnicastsReceivedPerInterval { get; init; }
    public long UnicastsPerInterval => UnicastsSentPerInterval + UnicastsReceivedPerInterval;

    public long NonUnicastsSent { get; init; }
    public long NonUnicastsReceived { get; init; }
    public long NonUnicastsTotal => NonUnicastsSent + NonUnicastsReceived;

    public long NonUnicastsSentPerInterval { get; init; }
    public long NonUnicastsReceivedPerInterval { get; init; }
    public long NonUnicastsPerInterval => NonUnicastsSentPerInterval + NonUnicastsReceivedPerInterval;

    public long CurrentBytesPerSecond { get; init; }
    public IReadOnlyList<NetworkGraphPoint> History { get; init; } = [];
}

public sealed record UserSessionInfo(
    string UserName,
    int SessionId,
    string Status,
    string ClientName,
    string SessionType,
    bool IsCurrentSession = false);

public sealed record ProcessorAffinityInfo(
    int ProcessorGroupCount,
    int CurrentGroup,
    int LogicalProcessorsInGroup,
    ulong AffinityMask);

public sealed class MonitoringTickSnapshot
{
    public DateTimeOffset Timestamp { get; init; }
    public required IReadOnlyList<AppWindowInfo> Applications { get; init; }
    public required IReadOnlyList<ProcessSnapshot> Processes { get; init; }
    public required IReadOnlyList<ServiceInfo> Services { get; init; }
    public required SystemPerformanceSnapshot Performance { get; init; }
    public required IReadOnlyList<NetworkAdapterSnapshot> NetworkAdapters { get; init; }
    public required IReadOnlyList<UserSessionInfo> Users { get; init; }

    public required IReadOnlyList<double> CpuTotalHistory { get; init; }
    public required IReadOnlyList<double> CpuKernelHistory { get; init; }
    public required IReadOnlyList<IReadOnlyList<double>> PerCoreTotalHistory { get; init; }
    public required IReadOnlyList<IReadOnlyList<double>> PerCoreKernelHistory { get; init; }
    public required IReadOnlyList<double> MemoryUsedPercentHistory { get; init; }
    public required IReadOnlyList<long> MemoryUsedMbHistory { get; init; }
}
