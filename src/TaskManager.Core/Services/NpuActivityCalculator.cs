using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class NpuActivityCalculator
{
    private IReadOnlyDictionary<string, NpuResidency>? previous;

    // Each controller supplies both counters in the same clock units. Weight
    // by measured time so that two fully active controllers still mean 100%.
    public double? Update(IReadOnlyDictionary<string, NpuResidency> current, bool reset = false)
    {
        var before = previous;
        previous = current;
        if (reset || before is null || before.Count != current.Count) return null;
        double running = 0, total = 0;
        foreach (var (key, now) in current)
        {
            if (!before.TryGetValue(key, out var old) || now.Running < old.Running || now.Total <= old.Total)
                return null;
            var active = now.Running - old.Running;
            var elapsed = now.Total - old.Total;
            if (active > elapsed) return null;
            running += active;
            total += elapsed;
        }
        return total > 0 ? 100 * running / total : null;
    }
}
