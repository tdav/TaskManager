using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Platform.MacOS;

[SupportedOSPlatform("macos")]
internal sealed class MacProcessNetworkProvider : IProcessNetworkProvider
{
    private const string Script = "/usr/bin/script";
    private Process? nettop;
    private Task<ProcessNetworkState>? reader;
    private CancellationTokenSource? cancellation;
    private Frame? latest;
    private long lastStartAttempt;
    private ProcessNetworkState failure = ProcessNetworkState.Waiting;

    public ProcessNetworkSample Sample(IReadOnlyList<ProcessRawSample> processes)
    {
        if (reader is { IsCompleted: true })
        {
            failure = reader.GetAwaiter().GetResult();
            Stop();
            return new(failure);
        }

        if (nettop is null)
        {
            if (lastStartAttempt != 0 && Stopwatch.GetElapsedTime(lastStartAttempt).TotalSeconds < 10)
                return new(failure);

            lastStartAttempt = Stopwatch.GetTimestamp();
            failure = Start();
        }

        var frame = Volatile.Read(ref latest);
        if (nettop is not null && Stopwatch.GetElapsedTime(frame?.Timestamp ?? lastStartAttempt).TotalSeconds > 4)
        {
            Stop();
            failure = ProcessNetworkState.Waiting;
            return new(failure);
        }

        if (frame is null)
            return new(failure);

        var counters = new Dictionary<int, ProcessNetworkCounter>();
        foreach (var process in processes)
        {
            // The process list can contain a replacement for a PID in an older nettop frame.
            bool started = process.ProcessStart > 0
                ? (ulong)process.ProcessStart <= frame.MachTime
                : process.ProcessStart < 0 && -process.ProcessStart <= frame.UtcTicks;
            if (started && frame.Counters.TryGetValue(process.Pid, out var counter))
                counters[process.Pid] = new(process.ProcessStart, counter.Sent, counter.Received);
        }

        return new(ProcessNetworkState.Available, frame.Timestamp / (double)Stopwatch.Frequency, counters);
    }

    private ProcessNetworkState Start()
    {
        // A pseudo-terminal makes nettop flush each frame instead of buffering several samples.
        var startInfo = new ProcessStartInfo(Script)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-q", "/dev/null", "/usr/bin/nettop", "-n", "-P", "-L", "0", "-s", "1", "-J", "bytes_in,bytes_out" })
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment["LC_ALL"] = "C";

        try
        {
            nettop = Process.Start(startInfo);
            if (nettop is null)
                return ProcessNetworkState.Unsupported;

            cancellation = new();
            reader = ReadFramesAsync(nettop, cancellation.Token);
            return ProcessNetworkState.Waiting;
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode is 1 or 13
                ? ProcessNetworkState.AccessDenied : ProcessNetworkState.Unsupported;
        }
    }

    private async Task<ProcessNetworkState> ReadFramesAsync(Process process, CancellationToken token)
    {
        try
        {
            var error = process.StandardError.ReadToEndAsync(token);
            Frame? current = null;
            bool sendFirst = false;
            while (await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                var header = line.AsSpan().TrimEnd(',');
                if (header.SequenceEqual(",bytes_in,bytes_out") || header.SequenceEqual(",bytes_out,bytes_in"))
                {
                    if (current is not null)
                        Volatile.Write(ref latest, current);
                    current = new(Stopwatch.GetTimestamp(), MacNative.mach_absolute_time(),
                        DateTime.UtcNow.Ticks, []);
                    sendFirst = header.StartsWith(",bytes_out", StringComparison.Ordinal);
                }
                else if (current is not null && TryReadCounter(line, sendFirst, out int pid, out var counter))
                {
                    current.Counters[pid] = counter;
                }
            }

            string message = await error.ConfigureAwait(false);
            return message.Contains("permitted", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("permission", StringComparison.OrdinalIgnoreCase)
                ? ProcessNetworkState.AccessDenied : ProcessNetworkState.Unsupported;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return ProcessNetworkState.Waiting;
        }
        catch (IOException)
        {
            return ProcessNetworkState.Waiting;
        }
    }

    private static bool TryReadCounter(string line, bool sendFirst, out int pid, out ByteCounter counter)
    {
        pid = 0;
        counter = default;

        // Parse from the right, because a process name can contain periods and commas.
        var row = line.AsSpan().TrimEnd(',');
        int lastComma = row.LastIndexOf(',');
        if (lastComma < 0)
            return false;
        int firstComma = row[..lastComma].LastIndexOf(',');
        if (firstComma < 0)
            return false;
        var nameAndPid = row[..firstComma].TrimEnd('"');
        int period = nameAndPid.LastIndexOf('.');
        if (period < 0 || !int.TryParse(nameAndPid[(period + 1)..], NumberStyles.None,
                CultureInfo.InvariantCulture, out pid)
            || !ulong.TryParse(row[(firstComma + 1)..lastComma], NumberStyles.None, CultureInfo.InvariantCulture, out ulong first)
            || !ulong.TryParse(row[(lastComma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out ulong second))
        {
            return false;
        }

        counter = sendFirst ? new(first, second) : new(second, first);
        return true;
    }

    private void Stop()
    {
        cancellation?.Cancel();
        if (nettop is not null)
        {
            try
            {
                if (!nettop.HasExited)
                    nettop.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }

            reader?.Wait(TimeSpan.FromMilliseconds(750));
            nettop.Dispose();
        }

        cancellation?.Dispose();
        cancellation = null;
        nettop = null;
        reader = null;
        Volatile.Write(ref latest, null);
    }

    public void Dispose() => Stop();

    private sealed record Frame(long Timestamp, ulong MachTime, long UtcTicks, Dictionary<int, ByteCounter> Counters);
    private readonly record struct ByteCounter(ulong Sent, ulong Received);
}
