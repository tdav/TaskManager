namespace TaskManager.Core.Models;

public readonly record struct AcceleratorSample(IReadOnlyList<AcceleratorCounter> Counters, double? GpuActivityPercent);

/// <summary>Engine includes the adapter identity. A client owns one cumulative busy-time counter.</summary>
public readonly record struct AcceleratorCounter(
    int Pid, bool IsNpu, string Engine, string Client, ulong BusyNanoseconds, int Capacity = 1);
