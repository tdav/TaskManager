using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class ProcessNetworkRateCalculator
{
    private Dictionary<int, ProcessNetworkCounter> previous = [];
    private double? previousTimestamp;
    private IReadOnlyDictionary<int, ProcessNetworkRate> lastRates = new Dictionary<int, ProcessNetworkRate>();

    public IReadOnlyDictionary<int, ProcessNetworkRate> Update(
        double timestamp, IReadOnlyDictionary<int, ProcessNetworkCounter> counters)
    {
        var rates = new Dictionary<int, ProcessNetworkRate>();
        if (previousTimestamp == timestamp)
        {
            foreach (var (pid, counter) in counters)
            {
                if (previous.TryGetValue(pid, out var old) && old.ProcessStart == counter.ProcessStart
                    && lastRates.TryGetValue(pid, out var rate))
                    rates[pid] = rate;
            }
            return rates;
        }

        if (previousTimestamp is double baseline && timestamp > baseline)
        {
            foreach (var (pid, counter) in counters)
            {
                if (previous.TryGetValue(pid, out var old)
                    && old.ProcessStart == counter.ProcessStart
                    && counter.SentBytes >= old.SentBytes
                    && counter.ReceivedBytes >= old.ReceivedBytes)
                {
                    rates[pid] = new(
                        ToRate(counter.SentBytes - old.SentBytes, timestamp - baseline),
                        ToRate(counter.ReceivedBytes - old.ReceivedBytes, timestamp - baseline));
                }
            }
        }

        previous = new(counters);
        previousTimestamp = timestamp;
        lastRates = rates;
        return rates;
    }

    public void Reset()
    {
        previous.Clear();
        previousTimestamp = null;
        lastRates = new Dictionary<int, ProcessNetworkRate>();
    }

    private static long ToRate(ulong bytes, double seconds)
    {
        double rate = bytes / seconds;
        return rate >= long.MaxValue ? long.MaxValue : (long)Math.Round(rate);
    }
}
