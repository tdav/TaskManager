using System.Diagnostics;
using TaskManager.Core.Services;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Platform.Linux;

internal sealed class LinuxAcceleratorProvider : IProcessAcceleratorProvider, INpuTelemetryProvider
{
    private readonly Dictionary<string, string> npuDevices = FindNpus();
    private readonly NpuActivityCalculator activity = new();
    public string? DeviceName => npuDevices.Count == 0 ? null : string.Join(", ", npuDevices.Values.Distinct());

    public NpuTelemetrySnapshot SampleNpu(bool resetBaseline, bool extended)
    {
        var values = new Dictionary<string, NpuResidency>();
        ulong micros = (ulong)(Stopwatch.GetTimestamp() * (1e6 / Stopwatch.Frequency));
        double? frequency = null;
        foreach (string path in npuDevices.Keys)
        {
            if (Read(path + "/npu_busy_time_us") is ulong busy)
                values.Add(path, new(busy, micros));
            frequency ??= Read(path + "/freq/current_freq") ?? Read(path + "/npu_current_frequency_mhz");
        }
        double? percent = activity.Update(values, resetBaseline);
        return new(DeviceName!, values.Count == npuDevices.Count ? percent : null, FrequencyMHz: frequency);
    }

    private static ulong? Read(string path)
    {
        try { return ulong.TryParse(File.ReadAllText(path).Trim(), out var n) ? n : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose() { }

    private static Dictionary<string, string> FindNpus()
    {
        var result = new Dictionary<string, string>();
        try
        {
            foreach (string path in Directory.EnumerateDirectories("/sys/class/accel", "accel*"))
            {
                string? driver = new DirectoryInfo(path + "/device/driver").LinkTarget;
                // /dev/accel also contains non-neural compute devices.
                string? name = Path.GetFileName(driver) switch
                {
                    "intel_vpu" or "ivpu" => "Intel NPU",
                    "amdxdna" => "AMD XDNA",
                    "rocket" => "Rockchip NPU",
                    "ethos-u" => "Arm Ethos-U",
                    _ => null
                };
                if (name != null) result.Add(path + "/device", name);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return result;
    }

    internal static double? ReadGpuActivity(string root)
    {
        double? busiest = null;
        try
        {
            foreach (var path in Directory.EnumerateDirectories(root, "card*"))
            {
                if (!int.TryParse(Path.GetFileName(path).AsSpan(4), out _)) continue;
                if (Read(path + "/device/gpu_busy_percent") is ulong percent && percent <= 100)
                    busiest = Math.Max(busiest ?? 0, percent);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return busiest;
    }

    public AcceleratorSample Sample(IReadOnlyList<ProcessRawSample> processes, bool resetBaseline = false)
    {
        var counters = new List<AcceleratorCounter>();
        var gpu = ReadGpuActivity("/sys/class/drm");
        if (!Directory.Exists("/dev/dri")) return new(counters, gpu);
        foreach (var process in processes)
        {
            if (process.Pid <= 0) continue;
            string root = $"/proc/{process.Pid}";
            try
            {
                foreach (var fd in new DirectoryInfo(root + "/fd").EnumerateFiles())
                {
                    string? device = fd.LinkTarget;
                    if (device is null) continue;
                    if (!device.StartsWith("/dev/dri/", StringComparison.Ordinal)) continue;
                    var lines = File.ReadAllLines(root + "/fdinfo/" + fd.Name);
                    counters.AddRange(Parse(process.Pid, device, false, lines));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A process may exit or restrict access to its descriptors.
            }
        }
        return new(counters, gpu);
    }

    internal static IEnumerable<AcceleratorCounter> Parse(int pid, string device, bool npu, string[] lines)
    {
        var fields = new Dictionary<string, string>();
        foreach (var line in lines)
        {
            int separator = line.IndexOf(':');
            if (separator > 0) fields[line[..separator]] = line[(separator + 1)..].Trim();
        }
        if (!fields.TryGetValue("drm-client-id", out string? client)) yield break;
        var adapter = fields.GetValueOrDefault("drm-pdev", device);
        const string prefix = "drm-engine-";
        foreach (var (name, value) in fields)
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !value.EndsWith(" ns", StringComparison.Ordinal)
                || !ulong.TryParse(value.AsSpan(0, value.Length - 3), out ulong time)) continue;
            string engine = name[prefix.Length..];
            int capacity = int.TryParse(fields.GetValueOrDefault("drm-engine-capacity-" + engine), out int count) ? count : 1;
            yield return new(pid, npu, adapter + "/" + engine, client, time, capacity);
        }
    }
}
