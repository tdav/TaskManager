using System.Globalization;
using TaskManager.Core.Localization;

namespace TaskManager.Core.Models;

public sealed record ColumnDescriptor<TId, TRow>(
    TId Id,
    string TitleKey,
    bool IsPinned,
    bool DefaultVisible,
    bool IsRightAligned,
    double DefaultWidth,
    Func<TRow, Localizer, string> FormatValue,
    Func<TRow, IComparable> SortKeySelector)
    where TId : struct, Enum;

public static class ColumnDefinitions
{
    private static string FormatLoad(double? value) => value.HasValue ? $"{value.Value:0.#}%" : "—";

    public static string FormatMemoryKb(long bytes, Localizer loc)
    {
        var kb = bytes / 1024;
        return $"{kb.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')} {loc["Val_KB"]}";
    }

    public static string FormatSignedMemoryKb(long deltaBytes, Localizer loc)
    {
        var kb = deltaBytes / 1024;
        var sign = kb > 0 ? "+" : "";
        return $"{sign}{kb.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')} {loc["Val_KB"]}";
    }

    public static string FormatBytesCount(long bytes, Localizer loc)
        => $"{bytes.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ')} {loc["Val_B"]}";

    public static string FormatCount(long count)
        => count.ToString("N0", CultureInfo.InvariantCulture).Replace(',', ' ');

    public static string FormatCpuTime(TimeSpan ts)
        => $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}";

    public static string FormatRatePerSec(long? value, Localizer loc)
    {
        if (value is not long bytesPerSec)
            return "—";

        bool ru = loc.Language == AppLanguage.Russian;
        if (bytesPerSec >= 1024 * 1024)
            return $"{bytesPerSec / (1024.0 * 1024.0):0.00} {(ru ? "МБ/с" : "MB/s")}";
        if (bytesPerSec >= 1024)
            return $"{bytesPerSec / 1024.0:0.0} {(ru ? "КБ/с" : "KB/s")}";
        return $"{bytesPerSec} {(ru ? "Б/с" : "B/s")}";
    }

    public static string FormatLinkSpeed(long bitsPerSec, Localizer loc)
    {
        if (bitsPerSec <= 0) return loc["Val_NA"];
        if (bitsPerSec >= 1_000_000_000)
            return loc.Language == AppLanguage.Russian
                ? $"{bitsPerSec / 1_000_000_000.0:0.##} Гбит/с"
                : $"{bitsPerSec / 1_000_000_000.0:0.##} Gbps";
        if (bitsPerSec >= 1_000_000)
            return loc.Language == AppLanguage.Russian
                ? $"{bitsPerSec / 1_000_000.0:0.##} Мбит/с"
                : $"{bitsPerSec / 1_000_000.0:0.##} Mbps";
        if (bitsPerSec >= 1_000)
            return loc.Language == AppLanguage.Russian
                ? $"{bitsPerSec / 1_000.0:0.##} Кбит/с"
                : $"{bitsPerSec / 1_000.0:0.##} Kbps";
        return $"{bitsPerSec} bps";
    }

    public static string FormatPriority(ProcessPriorityLevel prio, Localizer loc) => prio switch
    {
        ProcessPriorityLevel.Realtime => loc["Prio_Realtime"],
        ProcessPriorityLevel.High => loc["Prio_High"],
        ProcessPriorityLevel.AboveNormal => loc["Prio_AboveNormal"],
        ProcessPriorityLevel.Normal => loc["Prio_Normal"],
        ProcessPriorityLevel.BelowNormal => loc["Prio_BelowNormal"],
        ProcessPriorityLevel.Low => loc["Prio_Low"],
        _ => loc["Prio_Normal"]
    };

    public static string FormatUac(UacVirtualizationState state, Localizer loc) => state switch
    {
        UacVirtualizationState.Enabled => loc["Val_Enabled"],
        UacVirtualizationState.Disabled => loc["Val_Disabled"],
        UacVirtualizationState.NotAllowed => loc["Val_NotAllowed"],
        _ => loc["Val_NA"]
    };

    public static string FormatDep(DepState state, Localizer loc) => state switch
    {
        DepState.Enabled => loc["Val_Enabled"],
        DepState.Disabled => loc["Val_Disabled"],
        _ => loc["Val_NA"]
    };

    /// <summary>
    /// Process columns, including per-process network rates.
    /// </summary>
    public static IReadOnlyList<ColumnDescriptor<ProcessColumnId, ProcessSnapshot>> ProcessColumns { get; } =
    [
        new(ProcessColumnId.ImageName, "PCol_1", IsPinned: true, DefaultVisible: true, IsRightAligned: false, 180,
            (p, _) => p.TreeDisplayImageName, p => p.DisplayImageName),
        new(ProcessColumnId.Pid, "PCol_2", false, false, true, 120,
            (p, _) => p.Pid.ToString(CultureInfo.InvariantCulture), p => p.Pid),
        new(ProcessColumnId.SessionId, "PCol_4", false, false, true, 105,
            (p, _) => p.SessionId.ToString(CultureInfo.InvariantCulture), p => p.SessionId),
        new(ProcessColumnId.CpuUsage, "PCol_5", false, true, true, 78,
            (p, _) => $"{p.CpuUsageRounded}%", p => p.CpuUsagePercent),
        new(ProcessColumnId.GpuUsage, "PCol_GPU", false, true, true, 78,
            (p, _) => FormatLoad(p.GpuUsagePercent), p => p.GpuUsagePercent ?? -1),
        new(ProcessColumnId.CpuTime, "PCol_6", false, false, true, 105,
            (p, _) => FormatCpuTime(p.CpuTime), p => p.CpuTime),
        new(ProcessColumnId.WorkingSet, "PCol_7", false, false, true, 165,
            (p, l) => FormatMemoryKb(p.WorkingSetBytes, l), p => p.WorkingSetBytes),
        new(ProcessColumnId.PeakWorkingSet, "PCol_8", false, false, true, 185,
            (p, l) => FormatMemoryKb(p.PeakWorkingSetBytes, l), p => p.PeakWorkingSetBytes),
        new(ProcessColumnId.WorkingSetDelta, "PCol_9", false, false, true, 185,
            (p, l) => FormatSignedMemoryKb(p.WorkingSetDeltaBytes, l), p => p.WorkingSetDeltaBytes),
        new(ProcessColumnId.PrivateWorkingSet, "PCol_10", false, true, true, 205,
            (p, l) => FormatMemoryKb(p.PrivateWorkingSetBytes, l), p => p.PrivateWorkingSetBytes),
        new(ProcessColumnId.NetworkSend, "PCol_NetworkSend", false, true, true, 100,
            (p, l) => FormatRatePerSec(p.NetworkSendBytesPerSecond, l), p => p.NetworkSendBytesPerSecond ?? -1),
        new(ProcessColumnId.NetworkReceive, "PCol_NetworkReceive", false, true, true, 100,
            (p, l) => FormatRatePerSec(p.NetworkReceiveBytesPerSecond, l), p => p.NetworkReceiveBytesPerSecond ?? -1),
        new(ProcessColumnId.UserName, "PCol_3", false, true, false, 150,
            (p, _) => p.UserName, p => p.UserName),
        new(ProcessColumnId.CommitSize, "PCol_11", false, false, true, 175,
            (p, l) => FormatMemoryKb(p.CommitSizeBytes, l), p => p.CommitSizeBytes),
        new(ProcessColumnId.PagedPool, "PCol_12", false, false, true, 175,
            (p, l) => FormatMemoryKb(p.PagedPoolBytes, l), p => p.PagedPoolBytes),
        new(ProcessColumnId.NonPagedPool, "PCol_13", false, false, true, 180,
            (p, l) => FormatMemoryKb(p.NonPagedPoolBytes, l), p => p.NonPagedPoolBytes),
        new(ProcessColumnId.PageFaults, "PCol_14", false, false, true, 135,
            (p, _) => FormatCount(p.PageFaults), p => p.PageFaults),
        new(ProcessColumnId.PageFaultsDelta, "PCol_15", false, false, true, 180,
            (p, _) => FormatCount(p.PageFaultsDelta), p => p.PageFaultsDelta),
        new(ProcessColumnId.BasePriority, "PCol_16", false, false, false, 140,
            (p, l) => FormatPriority(p.BasePriority, l), p => (int)p.BasePriority),
        new(ProcessColumnId.Handles, "PCol_17", false, false, true, 118,
            (p, _) => FormatCount(p.Handles), p => p.Handles),
        new(ProcessColumnId.Threads, "PCol_18", false, false, true, 96,
            (p, _) => FormatCount(p.Threads), p => p.Threads),
        new(ProcessColumnId.UserObjects, "PCol_19", false, false, true, 125,
            (p, l) => p.UserObjects.HasValue ? FormatCount(p.UserObjects.Value) : l["Val_NA"],
            p => p.UserObjects ?? -1),
        new(ProcessColumnId.GdiObjects, "PCol_20", false, false, true, 125,
            (p, l) => p.GdiObjects.HasValue ? FormatCount(p.GdiObjects.Value) : l["Val_NA"],
            p => p.GdiObjects ?? -1),
        new(ProcessColumnId.IoReads, "PCol_21", false, false, true, 150,
            (p, _) => FormatCount(p.IoReads), p => p.IoReads),
        new(ProcessColumnId.IoWrites, "PCol_22", false, false, true, 150,
            (p, _) => FormatCount(p.IoWrites), p => p.IoWrites),
        new(ProcessColumnId.IoOther, "PCol_23", false, false, true, 150,
            (p, _) => FormatCount(p.IoOther), p => p.IoOther),
        new(ProcessColumnId.IoReadBytes, "PCol_24", false, false, true, 160,
            (p, l) => FormatBytesCount(p.IoReadBytes, l), p => p.IoReadBytes),
        new(ProcessColumnId.IoWriteBytes, "PCol_25", false, false, true, 160,
            (p, l) => FormatBytesCount(p.IoWriteBytes, l), p => p.IoWriteBytes),
        new(ProcessColumnId.IoOtherBytes, "PCol_26", false, false, true, 160,
            (p, l) => FormatBytesCount(p.IoOtherBytes, l), p => p.IoOtherBytes),
        new(ProcessColumnId.ImagePathName, "PCol_27", false, false, false, 250,
            (p, _) => p.ImagePathName, p => p.ImagePathName),
        new(ProcessColumnId.CommandLine, "PCol_28", false, true, false, 280,
            (p, _) => p.CommandLine, p => p.CommandLine),
        new(ProcessColumnId.UacVirtualization, "PCol_29", false, false, false, 150,
            (p, l) => FormatUac(p.UacVirtualization, l), p => (int)p.UacVirtualization),
        new(ProcessColumnId.Description, "PCol_30", false, true, false, 230,
            (p, _) => p.Description, p => p.Description),
        new(ProcessColumnId.Dep, "PCol_31", false, false, false, 160,
            (p, l) => FormatDep(p.Dep, l), p => (int)p.Dep)
    ];

    /// <summary>
    /// All 26 columns of the Windows 7 Task Manager "Networking" tab (PDF pp. 30-34).
    /// Default visible (4): AdapterName, NetworkUtilization, LinkSpeed, State.
    /// </summary>
    public static IReadOnlyList<ColumnDescriptor<NetworkColumnId, NetworkAdapterSnapshot>> NetworkColumns { get; } =
    [
        new(NetworkColumnId.AdapterName, "NCol_1", IsPinned: true, DefaultVisible: true, IsRightAligned: false, 210,
            (n, _) => n.AdapterName, n => n.AdapterName),
        new(NetworkColumnId.AdapterDescription, "NCol_2", false, false, false, 230,
            (n, _) => n.AdapterDescription, n => n.AdapterDescription),
        new(NetworkColumnId.NetworkUtilization, "NCol_3", false, true, true, 160,
            (n, _) => $"{n.NetworkUtilizationPercent:0.##}%", n => n.NetworkUtilizationPercent),
        new(NetworkColumnId.LinkSpeed, "NCol_4", false, true, true, 165,
            (n, l) => FormatLinkSpeed(n.LinkSpeedBitsPerSec, l), n => n.LinkSpeedBitsPerSec),
        new(NetworkColumnId.State, "NCol_5", false, true, false, 135,
            (n, l) => string.IsNullOrEmpty(n.StateText)
                ? (n.IsOperational ? l["Net_Connected"] : l["Net_Disconnected"])
                : n.StateText,
            n => n.IsOperational ? 1 : 0),
        new(NetworkColumnId.BytesSentThroughput, "NCol_6", false, false, true, 135,
            (n, _) => $"{n.BytesSentThroughputPercent:0.##}%", n => n.BytesSentThroughputPercent),
        new(NetworkColumnId.BytesReceivedThroughput, "NCol_7", false, false, true, 135,
            (n, _) => $"{n.BytesReceivedThroughputPercent:0.##}%", n => n.BytesReceivedThroughputPercent),
        new(NetworkColumnId.BytesThroughput, "NCol_8", false, false, true, 135,
            (n, _) => $"{n.BytesThroughputPercent:0.##}%", n => n.BytesThroughputPercent),
        new(NetworkColumnId.BytesSent, "NCol_9", false, false, true, 125,
            (n, _) => FormatCount(n.BytesSent), n => n.BytesSent),
        new(NetworkColumnId.BytesReceived, "NCol_10", false, false, true, 125,
            (n, _) => FormatCount(n.BytesReceived), n => n.BytesReceived),
        new(NetworkColumnId.BytesTotal, "NCol_11", false, false, true, 125,
            (n, _) => FormatCount(n.BytesTotal), n => n.BytesTotal),
        new(NetworkColumnId.BytesSentPerInterval, "NCol_12", false, false, true, 135,
            (n, _) => FormatCount(n.BytesSentPerInterval), n => n.BytesSentPerInterval),
        new(NetworkColumnId.BytesReceivedPerInterval, "NCol_13", false, false, true, 135,
            (n, _) => FormatCount(n.BytesReceivedPerInterval), n => n.BytesReceivedPerInterval),
        new(NetworkColumnId.BytesPerInterval, "NCol_14", false, false, true, 135,
            (n, _) => FormatCount(n.BytesPerInterval), n => n.BytesPerInterval),
        new(NetworkColumnId.UnicastsSent, "NCol_15", false, false, true, 125,
            (n, _) => FormatCount(n.UnicastsSent), n => n.UnicastsSent),
        new(NetworkColumnId.UnicastsReceived, "NCol_16", false, false, true, 125,
            (n, _) => FormatCount(n.UnicastsReceived), n => n.UnicastsReceived),
        new(NetworkColumnId.UnicastsTotal, "NCol_17", false, false, true, 125,
            (n, _) => FormatCount(n.UnicastsTotal), n => n.UnicastsTotal),
        new(NetworkColumnId.UnicastsSentPerInterval, "NCol_18", false, false, true, 135,
            (n, _) => FormatCount(n.UnicastsSentPerInterval), n => n.UnicastsSentPerInterval),
        new(NetworkColumnId.UnicastsReceivedPerInterval, "NCol_19", false, false, true, 135,
            (n, _) => FormatCount(n.UnicastsReceivedPerInterval), n => n.UnicastsReceivedPerInterval),
        new(NetworkColumnId.UnicastsPerInterval, "NCol_20", false, false, true, 135,
            (n, _) => FormatCount(n.UnicastsPerInterval), n => n.UnicastsPerInterval),
        new(NetworkColumnId.NonUnicastsSent, "NCol_21", false, false, true, 125,
            (n, _) => FormatCount(n.NonUnicastsSent), n => n.NonUnicastsSent),
        new(NetworkColumnId.NonUnicastsReceived, "NCol_22", false, false, true, 125,
            (n, _) => FormatCount(n.NonUnicastsReceived), n => n.NonUnicastsReceived),
        new(NetworkColumnId.NonUnicastsTotal, "NCol_23", false, false, true, 125,
            (n, _) => FormatCount(n.NonUnicastsTotal), n => n.NonUnicastsTotal),
        new(NetworkColumnId.NonUnicastsSentPerInterval, "NCol_24", false, false, true, 135,
            (n, _) => FormatCount(n.NonUnicastsSentPerInterval), n => n.NonUnicastsSentPerInterval),
        new(NetworkColumnId.NonUnicastsReceivedPerInterval, "NCol_25", false, false, true, 135,
            (n, _) => FormatCount(n.NonUnicastsReceivedPerInterval), n => n.NonUnicastsReceivedPerInterval),
        new(NetworkColumnId.NonUnicastsPerInterval, "NCol_26", false, false, true, 135,
            (n, _) => FormatCount(n.NonUnicastsPerInterval), n => n.NonUnicastsPerInterval)
    ];

    /// <summary>
    /// All 5 columns of the Windows 7 Task Manager "Users" tab (PDF pp. 34-35).
    /// </summary>
    public static IReadOnlyList<ColumnDescriptor<UserColumnId, UserSessionInfo>> UserColumns { get; } =
    [
        new(UserColumnId.UserName, "UCol_1", IsPinned: true, DefaultVisible: true, IsRightAligned: false, 160,
            (u, _) => u.UserName, u => u.UserName),
        new(UserColumnId.SessionId, "UCol_2", false, true, true, 75,
            (u, _) => u.SessionId.ToString(CultureInfo.InvariantCulture), u => u.SessionId),
        new(UserColumnId.Status, "UCol_3", false, true, false, 115,
            (u, _) => u.Status, u => u.Status),
        new(UserColumnId.ClientName, "UCol_4", false, true, false, 140,
            (u, _) => u.ClientName, u => u.ClientName),
        new(UserColumnId.SessionType, "UCol_5", false, true, false, 120,
            (u, _) => u.SessionType, u => u.SessionType)
    ];
}
