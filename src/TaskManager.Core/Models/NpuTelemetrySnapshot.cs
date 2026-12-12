namespace TaskManager.Core.Models;

public sealed record NpuTelemetrySnapshot(string DeviceName, double? ActivityPercent,
    double? PowerWatts = null, double? FrequencyMHz = null);

public readonly record struct NpuResidency(ulong Running, ulong Total);
