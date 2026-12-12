using System.Runtime.InteropServices;
using System.Diagnostics;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Platform.Windows;

internal sealed unsafe class WindowsAcceleratorProvider : IProcessAcceleratorProvider, INpuTelemetryProvider
{
    private readonly HashSet<string> npuLuids;
    public string? DeviceName { get; }
    private readonly List<AcceleratorCounter> npuCounters = [];
    private readonly EngineActivity gpu = new();
    private readonly EngineActivity npu = new();

    public WindowsAcceleratorProvider()
    {
        npuLuids = FindNpus(out string? description);
        DeviceName = npuLuids.Count == 0 ? null : description ?? "NPU";
    }

    public NpuTelemetrySnapshot SampleNpu(bool resetBaseline, bool extended)
        => new(DeviceName!, npu.Update(npuCounters, Stopwatch.GetTimestamp(), resetBaseline));

    internal sealed class EngineActivity
    {
        private Dictionary<string, ulong> previous = [];
        private long lastTick;

        // PDH returns all PIDs regardless of the process tab's user filter.
        // Combine clients on the same engine before selecting the busiest engine.
        internal double? Update(IEnumerable<AcceleratorCounter> counters, long now, bool reset)
        {
            var elapsed = Stopwatch.GetElapsedTime(lastTick, now).TotalNanoseconds;
            var current = new Dictionary<string, ulong>();
            var engines = new Dictionary<string, double>();
            foreach (var c in counters)
            {
                if (!current.TryAdd(c.Client, c.BusyNanoseconds) || !previous.TryGetValue(c.Client, out var old)
                    || old > c.BusyNanoseconds || elapsed <= 0 || reset) continue;
                engines[c.Engine] = engines.GetValueOrDefault(c.Engine) + (c.BusyNanoseconds - old) / elapsed;
            }
            previous = current;
            lastTick = now;
            return engines.Count == 0 ? null : Math.Min(100, engines.Values.Max() * 100);
        }
    }

    private nint query;
    private nint counter;

    public AcceleratorSample Sample(IReadOnlyList<ProcessRawSample> processes, bool resetBaseline = false)
    {
        var counters = ReadCounters();
        return new(counters, gpu.Update(counters, Stopwatch.GetTimestamp(), resetBaseline));
    }

    private List<AcceleratorCounter> ReadCounters()
    {
        npuCounters.Clear();
        List<AcceleratorCounter> result = [];
        if (query == 0)
        {
            if (PdhOpenQueryW(0, 0, out query) != 0) return result;
            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Running Time", 0, out counter) != 0)
            {
                Dispose();
                return result;
            }
        }
        if (PdhCollectQueryData(query) != 0) return result;

        const uint MoreData = 0x800007D2;
        uint bytes = 0;
        if (PdhGetRawCounterArrayW(counter, ref bytes, out _, null) != MoreData) return result;
        var buffer = new byte[bytes];
        fixed (byte* data = buffer)
        {
            if (PdhGetRawCounterArrayW(counter, ref bytes, out uint count, data) != 0) return result;
            var items = (RawItem*)data;
            for (int i = 0; i < count; i++)
            {
                var item = items[i];
                if (item.Value.Status > 1 || item.Name == null || item.Value.FirstValue < 0) continue;
                if (Parse(new string(item.Name), (ulong)item.Value.FirstValue, npuLuids) is { } sample)
                    (sample.IsNpu ? npuCounters : result).Add(sample);
            }
        }
        return result;
    }

    internal static AcceleratorCounter? Parse(string instance, ulong ticks, HashSet<string> npus)
    {
        // pid_123_luid_0x00000000_0x0000abcd_phys_0_eng_1_engtype_Compute
        var parts = instance.Split('_');
        if (parts.Length < 9 || parts[0] != "pid" || parts[2] != "luid" || !int.TryParse(parts[1], out int pid))
            return null;
        string luid = parts[3] + "_" + parts[4];
        return new(pid, npus.Contains(luid), string.Join('_', parts, 3, 6), instance, ticks * 100);
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = counter = 0;
    }

    // Direct DXCore ABI calls keep COM interop compatible with Native AOT.
    private static HashSet<string> FindNpus(out string? description)
    {
        description = null;
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Guid factoryId = new("78ee5945-c36e-4b13-a669-005dd11c0f06");
        Guid listId = new("526c7776-40e9-459b-b711-f32ad76dfc28");
        Guid adapterId = new("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e");
        Guid npuAttribute = new("d46140c4-add7-451b-9e56-06fe8c3b58ed");
        nint factory = 0, list = 0;
        try
        {
            if (DXCoreCreateAdapterFactory(&factoryId, &factory) < 0) return result;
            var createList = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, Guid*, nint*, int>)Slot(factory, 3);
            if (createList(factory, 1, &npuAttribute, &listId, &list) < 0) return result;
            var getCount = (delegate* unmanaged[Stdcall]<nint, uint>)Slot(list, 4);
            var getAdapter = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(list, 3);
            uint count = getCount(list);
            for (uint i = 0; i < count; i++)
            {
                nint adapter = 0;
                if (getAdapter(list, i, &adapterId, &adapter) < 0) continue;
                try
                {
                    var property = (delegate* unmanaged[Stdcall]<nint, uint, nuint, ulong*, int>)Slot(adapter, 6);
                    var sizeOf = (delegate* unmanaged[Stdcall]<nint, uint, nuint*, int>)Slot(adapter, 7);
                    nuint size;
                    if (description == null && sizeOf(adapter, 2 /* DriverDescription */, &size) >= 0 && size is > 1 and < 4096)
                    {
                        var bytes = new byte[size];
                        fixed (byte* data = bytes)
                            if (property(adapter, 2, size, (ulong*)data) >= 0)
                                description = System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                    }
                    ulong luid;
                    if (property(adapter, 0 /* InstanceLuid */, sizeof(ulong), &luid) >= 0)
                        result.Add($"0x{luid >> 32:x8}_0x{(uint)luid:x8}");
                }
                finally { Release(adapter); }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows versions do not provide DXCore.
        }
        finally
        {
            if (list != 0) Release(list);
            if (factory != 0) Release(factory);
        }
        return result;
    }

    private static nint Slot(nint obj, int index) => (*(nint**)obj)[index];
    private static void Release(nint obj) => ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawCounter
    {
        public uint Status, TimeLow, TimeHigh;
        public long FirstValue, SecondValue;
        public uint MultiCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawItem
    {
        public char* Name;
        public RawCounter Value;
    }

    [DllImport("dxcore.dll")] private static extern int DXCoreCreateAdapterFactory(Guid* id, nint* factory);
    [DllImport("pdh.dll")] private static extern uint PdhOpenQueryW(nint source, nuint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint user, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] private static extern uint PdhGetRawCounterArrayW(nint counter, ref uint bytes, out uint count, byte* data);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}
