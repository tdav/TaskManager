using System.ComponentModel;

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
    public long ProcessStart { get; init; }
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

public sealed class ProcessSnapshot : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required int Pid { get; init; }
    public int ParentPid { get; set; }
    public required string ImageName { get; set; }
    public bool Is32BitOn64BitOs { get; set; }
    public bool IsSystemIdle { get; set; }
    public bool IsCriticalSystemProcess { get; set; }
    public long CreationOrder { get; set; }

    /// <summary>
    /// Image name with Windows 7 WOW64 "*32" suffix when running 32-bit process on 64-bit OS.
    /// </summary>
    public string DisplayImageName => Is32BitOn64BitOs ? $"{ImageName} *32" : ImageName;

    public string TreePrefix { get; set; } = string.Empty;

    public string TreeDisplayImageName => string.IsNullOrEmpty(TreePrefix)
        ? DisplayImageName
        : $"{TreePrefix}{DisplayImageName}";

    public string UserName { get; set; } = string.Empty;
    public int SessionId { get; set; }
    public double CpuUsagePercent { get; set; }
    public int CpuUsageRounded => (int)Math.Clamp(Math.Round(CpuUsagePercent), 0, 100);
    public double? GpuUsagePercent { get; set; }
    public TimeSpan CpuTime { get; set; }
    public ProcessPriorityLevel BasePriority { get; set; } = ProcessPriorityLevel.Normal;

    public long WorkingSetBytes { get; set; }
    public long PeakWorkingSetBytes { get; set; }
    public long WorkingSetDeltaBytes { get; set; }
    public long PrivateWorkingSetBytes { get; set; }
    public long CommitSizeBytes { get; set; }
    public long PagedPoolBytes { get; set; }
    public long NonPagedPoolBytes { get; set; }
    public long PageFaults { get; set; }
    public long PageFaultsDelta { get; set; }

    public int Handles { get; set; }
    public int Threads { get; set; }
    public int? UserObjects { get; set; }
    public int? GdiObjects { get; set; }

    public long IoReads { get; set; }
    public long IoWrites { get; set; }
    public long IoOther { get; set; }
    public long IoReadBytes { get; set; }
    public long IoWriteBytes { get; set; }
    public long IoOtherBytes { get; set; }
    public long IoDiskBytesPerSec { get; set; }
    public long? NetworkSendBytesPerSecond { get; set; }
    public long? NetworkReceiveBytesPerSecond { get; set; }
    public ProcessNetworkState NetworkState { get; set; }

    public string ImagePathName { get; set; } = string.Empty;
    public string CommandLine { get; set; } = string.Empty;
    public UacVirtualizationState UacVirtualization { get; set; } = UacVirtualizationState.NotApplicable;
    public string Description { get; set; } = string.Empty;
    public DepState Dep { get; set; } = DepState.NotApplicable;
    public string HostedServicesSummary { get; set; } = string.Empty;

    public ProcessSnapshot Clone()
    {
        var copy = new ProcessSnapshot
        {
            Pid = Pid,
            ImageName = ImageName
        };
        copy.UpdateFrom(this, notify: false);
        return copy;
    }

    public void UpdateFrom(ProcessSnapshot source, bool notify = true)
    {
        bool changed =
            ParentPid != source.ParentPid ||
            !string.Equals(ImageName, source.ImageName, StringComparison.Ordinal) ||
            Is32BitOn64BitOs != source.Is32BitOn64BitOs ||
            IsSystemIdle != source.IsSystemIdle ||
            IsCriticalSystemProcess != source.IsCriticalSystemProcess ||
            CreationOrder != source.CreationOrder ||
            !string.Equals(UserName, source.UserName, StringComparison.Ordinal) ||
            SessionId != source.SessionId ||
            Math.Abs(CpuUsagePercent - source.CpuUsagePercent) > 0.001 ||
            GpuUsagePercent != source.GpuUsagePercent ||
            CpuTime != source.CpuTime ||
            BasePriority != source.BasePriority ||
            WorkingSetBytes != source.WorkingSetBytes ||
            PeakWorkingSetBytes != source.PeakWorkingSetBytes ||
            WorkingSetDeltaBytes != source.WorkingSetDeltaBytes ||
            PrivateWorkingSetBytes != source.PrivateWorkingSetBytes ||
            CommitSizeBytes != source.CommitSizeBytes ||
            PagedPoolBytes != source.PagedPoolBytes ||
            NonPagedPoolBytes != source.NonPagedPoolBytes ||
            PageFaults != source.PageFaults ||
            PageFaultsDelta != source.PageFaultsDelta ||
            Handles != source.Handles ||
            Threads != source.Threads ||
            UserObjects != source.UserObjects ||
            GdiObjects != source.GdiObjects ||
            IoReads != source.IoReads ||
            IoWrites != source.IoWrites ||
            IoOther != source.IoOther ||
            IoReadBytes != source.IoReadBytes ||
            IoWriteBytes != source.IoWriteBytes ||
            IoOtherBytes != source.IoOtherBytes ||
            NetworkSendBytesPerSecond != source.NetworkSendBytesPerSecond ||
            NetworkReceiveBytesPerSecond != source.NetworkReceiveBytesPerSecond ||
            NetworkState != source.NetworkState ||
            IoDiskBytesPerSec != source.IoDiskBytesPerSec ||
            !string.Equals(ImagePathName, source.ImagePathName, StringComparison.Ordinal) ||
            !string.Equals(CommandLine, source.CommandLine, StringComparison.Ordinal) ||
            UacVirtualization != source.UacVirtualization ||
            !string.Equals(Description, source.Description, StringComparison.Ordinal) ||
            Dep != source.Dep ||
            !string.Equals(HostedServicesSummary, source.HostedServicesSummary, StringComparison.Ordinal) ||
            !string.Equals(TreePrefix, source.TreePrefix, StringComparison.Ordinal);

        if (!changed)
            return;

        ParentPid = source.ParentPid;
        ImageName = source.ImageName;
        Is32BitOn64BitOs = source.Is32BitOn64BitOs;
        IsSystemIdle = source.IsSystemIdle;
        IsCriticalSystemProcess = source.IsCriticalSystemProcess;
        CreationOrder = source.CreationOrder;
        UserName = source.UserName;
        SessionId = source.SessionId;
        CpuUsagePercent = source.CpuUsagePercent;
        GpuUsagePercent = source.GpuUsagePercent;
        CpuTime = source.CpuTime;
        BasePriority = source.BasePriority;
        WorkingSetBytes = source.WorkingSetBytes;
        PeakWorkingSetBytes = source.PeakWorkingSetBytes;
        WorkingSetDeltaBytes = source.WorkingSetDeltaBytes;
        PrivateWorkingSetBytes = source.PrivateWorkingSetBytes;
        CommitSizeBytes = source.CommitSizeBytes;
        PagedPoolBytes = source.PagedPoolBytes;
        NonPagedPoolBytes = source.NonPagedPoolBytes;
        PageFaults = source.PageFaults;
        PageFaultsDelta = source.PageFaultsDelta;
        Handles = source.Handles;
        Threads = source.Threads;
        UserObjects = source.UserObjects;
        GdiObjects = source.GdiObjects;
        IoReads = source.IoReads;
        IoWrites = source.IoWrites;
        IoOther = source.IoOther;
        IoReadBytes = source.IoReadBytes;
        IoWriteBytes = source.IoWriteBytes;
        IoOtherBytes = source.IoOtherBytes;
        IoDiskBytesPerSec = source.IoDiskBytesPerSec;
        NetworkSendBytesPerSecond = source.NetworkSendBytesPerSecond;
        NetworkReceiveBytesPerSecond = source.NetworkReceiveBytesPerSecond;
        NetworkState = source.NetworkState;
        ImagePathName = source.ImagePathName;
        CommandLine = source.CommandLine;
        UacVirtualization = source.UacVirtualization;
        Description = source.Description;
        Dep = source.Dep;
        HostedServicesSummary = source.HostedServicesSummary;
        TreePrefix = source.TreePrefix;

        if (notify)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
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

public sealed class NetworkAdapterSnapshot : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required string AdapterId { get; init; }
    public required string AdapterName { get; set; }
    public string AdapterDescription { get; set; } = string.Empty;
    public double NetworkUtilizationPercent { get; set; }
    public long LinkSpeedBitsPerSec { get; set; }
    public bool IsOperational { get; set; }
    public string StateText { get; set; } = string.Empty;

    public double BytesSentThroughputPercent { get; set; }
    public double BytesReceivedThroughputPercent { get; set; }
    public double BytesThroughputPercent { get; set; }

    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
    public long BytesTotal => BytesSent + BytesReceived;

    public long BytesSentPerInterval { get; set; }
    public long BytesReceivedPerInterval { get; set; }
    public long BytesPerInterval => BytesSentPerInterval + BytesReceivedPerInterval;

    public long UnicastsSent { get; set; }
    public long UnicastsReceived { get; set; }
    public long UnicastsTotal => UnicastsSent + UnicastsReceived;

    public long UnicastsSentPerInterval { get; set; }
    public long UnicastsReceivedPerInterval { get; set; }
    public long UnicastsPerInterval => UnicastsSentPerInterval + UnicastsReceivedPerInterval;

    public long NonUnicastsSent { get; set; }
    public long NonUnicastsReceived { get; set; }
    public long NonUnicastsTotal => NonUnicastsSent + NonUnicastsReceived;

    public long NonUnicastsSentPerInterval { get; set; }
    public long NonUnicastsReceivedPerInterval { get; set; }
    public long NonUnicastsPerInterval => NonUnicastsSentPerInterval + NonUnicastsReceivedPerInterval;

    public long CurrentBytesPerSecond { get; set; }
    public IReadOnlyList<NetworkGraphPoint> History { get; set; } = [];

    public NetworkAdapterSnapshot Clone()
    {
        var copy = new NetworkAdapterSnapshot
        {
            AdapterId = AdapterId,
            AdapterName = AdapterName
        };
        copy.UpdateFrom(this, notify: false);
        return copy;
    }

    public void UpdateFrom(NetworkAdapterSnapshot source, bool notify = true)
    {
        AdapterName = source.AdapterName;
        AdapterDescription = source.AdapterDescription;
        NetworkUtilizationPercent = source.NetworkUtilizationPercent;
        LinkSpeedBitsPerSec = source.LinkSpeedBitsPerSec;
        IsOperational = source.IsOperational;
        StateText = source.StateText;
        BytesSentThroughputPercent = source.BytesSentThroughputPercent;
        BytesReceivedThroughputPercent = source.BytesReceivedThroughputPercent;
        BytesThroughputPercent = source.BytesThroughputPercent;
        BytesSent = source.BytesSent;
        BytesReceived = source.BytesReceived;
        BytesSentPerInterval = source.BytesSentPerInterval;
        BytesReceivedPerInterval = source.BytesReceivedPerInterval;
        UnicastsSent = source.UnicastsSent;
        UnicastsReceived = source.UnicastsReceived;
        UnicastsSentPerInterval = source.UnicastsSentPerInterval;
        UnicastsReceivedPerInterval = source.UnicastsReceivedPerInterval;
        NonUnicastsSent = source.NonUnicastsSent;
        NonUnicastsReceived = source.NonUnicastsReceived;
        NonUnicastsSentPerInterval = source.NonUnicastsSentPerInterval;
        NonUnicastsReceivedPerInterval = source.NonUnicastsReceivedPerInterval;
        CurrentBytesPerSecond = source.CurrentBytesPerSecond;
        History = source.History;

        if (notify)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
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
    public double? GpuActivityPercent { get; init; }
    public IReadOnlyList<double> GpuActivityHistory { get; init; } = [];
    public NpuTelemetrySnapshot? Npu { get; init; }
    public IReadOnlyList<double> NpuActivityHistory { get; init; } = [];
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
