using System.Runtime.InteropServices;
using TaskManager.Core.Models;

namespace TaskManager.Platform.MacOS;

internal sealed partial class MacAcceleratorProvider
{
    // IOReport is optional and resolved at runtime. Match names rather than
    // relying on state positions, which differ between generations of chips.
    private sealed class AneChannel(string name) : IDisposable
    {
        public string Name => name;
        private nint group, subscription, subscribed, channelsKey, statusKey, runningKey;

        public static AneChannel? Open(string name)
        {
            var channel = new AneChannel(name);
            var id = Key(name);
            var state = Key("IOP State");
            try
            {
                channel.group = IOReportCopyChannelsInGroup(id, state, 0, 0, 0);
                if (channel.group == 0) return null;
                channel.subscription = IOReportCreateSubscription(0, channel.group, out channel.subscribed, 0, 0);
                if (channel.subscription == 0) return null;
                channel.channelsKey = Key("IOReportChannels");
                channel.statusKey = Key("status");
                channel.runningKey = Key("Running");
                return channel;
            }
            finally
            {
                CFRelease(id);
                CFRelease(state);
                if (channel.subscription == 0) channel.Dispose();
            }
        }

        public NpuResidency? Read()
        {
            nint data = IOReportCreateSamples(subscription, group, 0);
            if (data == 0) return null;
            try
            {
                nint array = CFDictionaryGetValue(data, channelsKey);
                if (array == 0 || CFGetTypeID(array) != CFArrayGetTypeID()) return null;
                for (int i = 0; i < CFArrayGetCount(array); i++)
                {
                    var channel = CFArrayGetValueAtIndex(array, i);
                    var label = IOReportChannelGetChannelName(channel);
                    if (label == 0 || CFEqual(label, statusKey) == 0) continue;
                    int count = IOReportStateGetCount(channel);
                    if (count is < 2 or > 128) continue;
                    ulong total = 0;
                    ulong? running = null;
                    for (int j = 0; j < count; j++)
                    {
                        long time = IOReportStateGetResidency(channel, j);
                        if (time < 0 || ulong.MaxValue - total < (ulong)time) return null;
                        total += (ulong)time;
                        var key = IOReportStateGetNameForIndex(channel, j);
                        if (key != 0 && CFEqual(key, runningKey) != 0) running = (ulong)time;
                    }
                    if (running.HasValue) return new(running.Value, total);
                }
                return null;
            }
            finally { CFRelease(data); }
        }

        public void Dispose()
        {
            if (subscription != 0) CFRelease(subscription);
            if (subscribed != 0) CFRelease(subscribed);
            if (group != 0) CFRelease(group);
            if (channelsKey != 0) CFRelease(channelsKey);
            if (statusKey != 0) CFRelease(statusKey);
            if (runningKey != 0) CFRelease(runningKey);
        }
    }

    private const string Report = "/usr/lib/libIOReport.dylib";
    [DllImport(CF)] private static extern byte CFEqual(nint a, nint b);
    [DllImport(Report)] private static extern nint IOReportCopyChannelsInGroup(nint group, nint subgroup, ulong a, ulong b, ulong c);
    [DllImport(Report)] private static extern nint IOReportCreateSubscription(nint allocator, nint group, out nint subscribed, ulong options, nint reserved);
    [DllImport(Report)] private static extern nint IOReportCreateSamples(nint subscription, nint group, nint reserved);
    [DllImport(Report)] private static extern nint IOReportChannelGetChannelName(nint channel);
    [DllImport(Report)] private static extern int IOReportStateGetCount(nint channel);
    [DllImport(Report)] private static extern nint IOReportStateGetNameForIndex(nint channel, int index);
    [DllImport(Report)] private static extern long IOReportStateGetResidency(nint channel, int index);
}
