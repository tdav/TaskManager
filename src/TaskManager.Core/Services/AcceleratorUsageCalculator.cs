using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class AcceleratorUsageCalculator
{
    private readonly record struct Key(int Pid, long Start, string Engine, string Client);
    private Dictionary<Key, ulong> previous = [];
    private double previousSeconds;

    public void Reset() => previous.Clear();

    public void Apply(double seconds, IReadOnlyList<ProcessRawSample> processes,
        IEnumerable<AcceleratorCounter> counters, IReadOnlyList<ProcessSnapshot> rows)
    {
        var starts = new Dictionary<int, long>(processes.Count);
        foreach (var process in processes)
            starts[process.Pid] = process.ProcessStart;

        double intervalNs = (seconds - previousSeconds) * 1e9;
        var current = new Dictionary<Key, ulong>();
        var engines = new Dictionary<(int Pid, string Engine), double>();
        foreach (var c in counters)
        {
            if (c.IsNpu || c.Pid <= 0 || !starts.TryGetValue(c.Pid, out long start) || start == 0 || c.Capacity <= 0)
                continue;

            var key = new Key(c.Pid, start, c.Engine, c.Client);
            // Duplicated DRM file descriptors may describe the same client.
            if (!current.TryAdd(key, c.BusyNanoseconds) || !previous.TryGetValue(key, out var before)
                || c.BusyNanoseconds < before || intervalNs <= 0)
                continue;

            var engine = (c.Pid, c.Engine);
            engines[engine] = engines.GetValueOrDefault(engine)
                + (c.BusyNanoseconds - before) * 100.0 / (intervalNs * c.Capacity);
        }

        var loads = new Dictionary<int, double>();
        foreach (var (engine, percent) in engines)
        {
            var key = engine.Pid;
            loads[key] = Math.Min(100, Math.Max(loads.GetValueOrDefault(key), percent));
        }
        foreach (var row in rows)
            row.GpuUsagePercent = loads.TryGetValue(row.Pid, out var gpu) ? gpu : null;
        previous = current;
        previousSeconds = seconds;
    }
}
