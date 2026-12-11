namespace TaskManager.Core.Models;

public enum ProcessNetworkState
{
    Waiting,
    Available,
    AccessDenied,
    Unsupported
}

public readonly record struct ProcessNetworkCounter(long ProcessStart, ulong SentBytes, ulong ReceivedBytes);

public sealed record ProcessNetworkSample(
    ProcessNetworkState State,
    double Timestamp = 0,
    IReadOnlyDictionary<int, ProcessNetworkCounter>? Counters = null);

public readonly record struct ProcessNetworkRate(long SentBytesPerSecond, long ReceivedBytesPerSecond);
