using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager.Platform.MacOS;

[SupportedOSPlatform("macos")]
internal sealed partial class MacAcceleratorProvider : IProcessAcceleratorProvider, INpuTelemetryProvider, IExtendedNpuMonitoring
{
    private readonly NpuActivityCalculator activity = new();
    private readonly MacNpuPowerClient power = new();
    private readonly List<AneChannel> channels = [];
    private readonly string[] groups = DetectAne();
    public string? DeviceName => groups.Length == 0 ? null : "Apple Neural Engine";

    private static string[] DetectAne()
    {
        var result = new List<string>();
        for (int i = 0; i < 16; i++)
        {
            string name = i == 0 ? "ANE" : $"ANE{i}";
            uint service = IOServiceGetMatchingService(0, IOServiceNameMatching(name.ToLowerInvariant()));
            if (service == 0) break;
            IOObjectRelease(service);
            result.Add(name);
        }
        return result.ToArray();
    }

    public bool Configure(bool enabled) => MacNpuHelper.Configure(enabled);

    public NpuTelemetrySnapshot SampleNpu(bool resetBaseline, bool extended)
    {
        var extra = power.Latest(extended);
        if (channels.Count == 0)
        {
            foreach (string group in groups)
            {
                if (AneChannel.Open(group) is not { } channel)
                {
                    CloseChannels();
                    break;
                }
                channels.Add(channel);
            }
        }
        var counters = new Dictionary<string, NpuResidency>();
        foreach (var channel in channels)
        {
            if (channel.Read() is not { } value)
            {
                counters.Clear();
                break;
            }
            counters[channel.Name] = value;
        }
        if (counters.Count == 0) CloseChannels();
        return new(DeviceName!, activity.Update(counters, resetBaseline), extra.Watts, extra.MHz);
    }

    private void CloseChannels()
    {
        foreach (var channel in channels) channel.Dispose();
        channels.Clear();
    }

    private readonly nint creatorKey = Key("IOUserClientCreator");
    private readonly nint usageKey = Key("AppUsage");
    private readonly nint timeKey = Key("accumulatedGPUTime");

    private readonly nint statisticsKey = Key("PerformanceStatistics");
    private readonly nint utilizationKey = Key("Device Utilization %");

    private long? ReadGpuActivity(uint device)
    {
        var stats = IORegistryEntryCreateCFProperty(device, statisticsKey, 0, 0);
        if (stats == 0) return null;
        try
        {
            if (CFGetTypeID(stats) != CFDictionaryGetTypeID()) return null;
            var number = CFDictionaryGetValue(stats, utilizationKey);
            if (number != 0 && CFGetTypeID(number) == CFNumberGetTypeID()
                && CFNumberGetValue(number, 4 /* kCFNumberSInt64Type */, out long percent) != 0
                && percent is >= 0 and <= 100)
                return percent;
            return null;
        }
        finally { CFRelease(stats); }
    }

    public AcceleratorSample Sample(IReadOnlyList<ProcessRawSample> processes, bool resetBaseline = false)
    {
        List<AcceleratorCounter> counters = [];
        double? gpu = null;
        if (IOServiceGetMatchingServices(0, IOServiceMatching("IOAccelerator"), out var devices) != 0)
            return new(counters, null);

        foreach (var device in Entries(devices))
        {
            if (ReadGpuActivity(device) is long percent) gpu = Math.Max(gpu ?? 0, percent);

            // Mach port names can change on every enumeration. Registry IDs are stable.
            if (IORegistryEntryGetRegistryEntryID(device, out var adapterId) != 0
                || IORegistryEntryGetChildIterator(device, "IOService", out var children) != 0)
                continue;
            foreach (var child in Entries(children))
            {
                if (IOObjectConformsTo(child, "AGXDeviceUserClient") == 0
                    || IORegistryEntryGetRegistryEntryID(child, out var id) != 0)
                    continue;

                int pid = ReadPid(child);
                if (pid > 0 && ReadTime(child) is ulong time)
                    counters.Add(new(pid, false, adapterId.ToString(), id.ToString(), time));
            }
        }
        return new(counters, gpu);
    }

    private static IEnumerable<uint> Entries(uint iterator)
    {
        try
        {
            uint entry;
            while ((entry = IOIteratorNext(iterator)) != 0)
            {
                try { yield return entry; }
                finally { IOObjectRelease(entry); }
            }
        }
        finally { IOObjectRelease(iterator); }
    }

    private unsafe int ReadPid(uint client)
    {
        var creator = IORegistryEntryCreateCFProperty(client, creatorKey, 0, 0);
        if (creator == 0) return 0;
        try
        {
            byte* text = stackalloc byte[1024];
            if (CFGetTypeID(creator) != CFStringGetTypeID() || CFStringGetCString(creator, text, 1024, Utf8) == 0)
                return 0;
            var value = new ReadOnlySpan<byte>(text, 1024);
            int comma = value.IndexOf((byte)',');
            return comma > 4 && value.StartsWith("pid "u8) && int.TryParse(value[4..comma], out int pid) ? pid : 0;
        }
        finally { CFRelease(creator); }
    }

    private ulong? ReadTime(uint client)
    {
        var usage = IORegistryEntryCreateCFProperty(client, usageKey, 0, 0);
        if (usage == 0) return null;
        try
        {
            if (CFGetTypeID(usage) != CFArrayGetTypeID()) return null;
            ulong? total = null;
            var count = CFArrayGetCount(usage);
            for (int i = 0; i < count; i++)
            {
                var entry = CFArrayGetValueAtIndex(usage, i);
                if (CFGetTypeID(entry) != CFDictionaryGetTypeID()) continue;
                var number = CFDictionaryGetValue(entry, timeKey);
                if (number != 0 && CFGetTypeID(number) == CFNumberGetTypeID()
                    && CFNumberGetValue(number, 4 /* kCFNumberSInt64Type */, out long time) != 0 && time >= 0)
                    total = (total ?? 0) + (ulong)time;
            }
            return total;
        }
        finally { CFRelease(usage); }
    }

    public void Dispose()
    {
        CloseChannels();
        CFRelease(creatorKey);
        CFRelease(usageKey);
        CFRelease(timeKey);
        CFRelease(statisticsKey);
        CFRelease(utilizationKey);
    }

    private const string IO = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;
    private static nint Key(string value) => CFStringCreateWithCString(0, value, Utf8);

    [DllImport(IO)] private static extern nint IOServiceNameMatching(string name);
    [DllImport(IO)] private static extern nint IOServiceMatching(string name);
    [DllImport(IO)] private static extern uint IOServiceGetMatchingService(uint port, nint match);
    [DllImport(IO)] private static extern int IOServiceGetMatchingServices(uint port, nint match, out uint iter);
    [DllImport(IO)] private static extern int IORegistryEntryGetChildIterator(uint entry, string plane, out uint iter);
    [DllImport(IO)] private static extern int IORegistryEntryGetRegistryEntryID(uint entry, out ulong id);
    [DllImport(IO)] private static extern uint IOIteratorNext(uint iter);
    [DllImport(IO)] private static extern uint IOObjectConformsTo(uint entry, string name);
    [DllImport(IO)] private static extern int IOObjectRelease(uint entry);
    [DllImport(IO)] private static extern nint IORegistryEntryCreateCFProperty(uint entry, nint key, nint allocator, uint options);
    [DllImport(CF)] private static extern nint CFStringCreateWithCString(nint allocator, string text, uint encoding);
    [DllImport(CF)] private static extern unsafe byte CFStringGetCString(nint value, byte* buffer, nint length, uint encoding);
    [DllImport(CF)] private static extern nuint CFGetTypeID(nint value);
    [DllImport(CF)] private static extern nuint CFStringGetTypeID();
    [DllImport(CF)] private static extern nuint CFArrayGetTypeID();
    [DllImport(CF)] private static extern nuint CFNumberGetTypeID();
    [DllImport(CF)] private static extern nuint CFDictionaryGetTypeID();
    [DllImport(CF)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(CF)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(CF)] private static extern nint CFDictionaryGetValue(nint dictionary, nint key);
    [DllImport(CF)] private static extern byte CFNumberGetValue(nint number, nint type, out long value);
    [DllImport(CF)] private static extern void CFRelease(nint value);
}
