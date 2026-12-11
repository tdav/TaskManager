using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsProcessNetworkProvider : IProcessNetworkProvider
{
    private const uint RealTimeMode = 0x00000100;
    private const uint SystemLoggerMode = 0x02000000;
    private const uint TraceNetworkTcpIp = 0x00010000;
    private const uint ProcessEventRecords = 0x10000000;
    private const uint Query = 0;
    private const uint Stop = 1;
    private const ulong InvalidTrace = ulong.MaxValue;
    private static readonly Guid TcpIp = new("9a280ac0-c8e0-11d1-84e2-00c04fb998a2");
    private static readonly Guid UdpIp = new("bf3a50c5-a9c9-4988-a005-2df0b7c80f80");

    private readonly Lock counterLock = new();
    private readonly string sessionName = $"TaskManager-Network-{Environment.ProcessId}-{Guid.NewGuid():N}";
    private readonly Guid sessionId = Guid.NewGuid();
    private readonly RecordCallback callback;
    private Dictionary<int, ProcessNetworkCounter> counters = [];
    private ulong session;
    private ulong trace = InvalidTrace;
    private Task? consumer;
    private ulong previousLoss;
    private ProcessNetworkState startupFailure = ProcessNetworkState.Waiting;
    private long lastStartAttempt;

    public unsafe WindowsProcessNetworkProvider()
    {
        callback = CountEvent;
    }

    public ProcessNetworkSample Sample(IReadOnlyList<ProcessRawSample> processes)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return new(ProcessNetworkState.Unsupported);

        if (consumer?.IsCompleted == true)
        {
            StopSession();
            startupFailure = ProcessNetworkState.Waiting;
            return new(startupFailure);
        }

        if (session == 0)
        {
            if (lastStartAttempt != 0 && Stopwatch.GetElapsedTime(lastStartAttempt).TotalSeconds < 10)
                return new(startupFailure);

            lastStartAttempt = Stopwatch.GetTimestamp();
            startupFailure = StartSession();
            if (startupFailure != ProcessNetworkState.Available)
                return new(startupFailure);
        }

        var props = CreateProperties();
        if (ControlTrace(session, null, ref props, Query) != 0)
        {
            StopSession();
            startupFailure = ProcessNetworkState.Waiting;
            return new(ProcessNetworkState.Waiting);
        }

        ulong loss = (ulong)props.EventsLost + props.RealTimeBuffersLost;
        lock (counterLock)
        {
            bool lostEvents = loss != previousLoss;
            previousLoss = loss;

            var current = new Dictionary<int, ProcessNetworkCounter>(processes.Count);
            foreach (var process in processes)
            {
                if (process.Pid <= 0 || process.ProcessStart <= 0)
                    continue;

                current[process.Pid] = !lostEvents && counters.TryGetValue(process.Pid, out var counter)
                    && counter.ProcessStart == process.ProcessStart ? counter : new(process.ProcessStart, 0, 0);
            }

            // Publish a snapshot. Callbacks mutate a different dictionary.
            counters = new(current);
            return lostEvents ? new(ProcessNetworkState.Waiting) : new(ProcessNetworkState.Available,
                Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, current);
        }
    }

    private ProcessNetworkState StartSession()
    {
        var props = CreateProperties();
        uint result = StartTrace(out session, sessionName, ref props);
        if (result != 0)
        {
            session = 0;
            return Failure(result);
        }

        nint loggerName = Marshal.StringToHGlobalUni(sessionName);
        var logfile = new TraceLogfile
        {
            LoggerName = loggerName,
            ProcessTraceMode = RealTimeMode | ProcessEventRecords,
            EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback)
        };
        trace = OpenTrace(ref logfile);
        if (trace == InvalidTrace)
        {
            result = (uint)Marshal.GetLastPInvokeError();
            Marshal.FreeHGlobal(loggerName);
            StopSession();
            return Failure(result);
        }

        ulong activeTrace = trace;
        consumer = Task.Factory.StartNew(() =>
        {
            try
            {
                ProcessTrace(in activeTrace, 1, 0, 0);
                GC.KeepAlive(callback);
            }
            finally
            {
                Marshal.FreeHGlobal(loggerName);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return ProcessNetworkState.Available;
    }

    private static ProcessNetworkState Failure(uint error) => error is 5 or 1314
        ? ProcessNetworkState.AccessDenied : ProcessNetworkState.Unsupported;

    private unsafe TraceProperties CreateProperties() => new()
    {
        TotalSize = (uint)sizeof(TraceProperties),
        SessionId = sessionId,
        ClientContext = 2, // System time, in FILETIME units, to compare with process creation.
        WnodeFlags = 0x00020000, // WNODE_FLAG_TRACED_GUID
        BufferSize = 64,
        LogFileMode = RealTimeMode | SystemLoggerMode,
        FlushTimer = 1,
        EnableFlags = TraceNetworkTcpIp,
        LoggerNameOffset = 120
    };

    private unsafe void CountEvent(EventRecord* record)
    {
        if (record->Version < 2 || (record->ProviderId != TcpIp && record->ProviderId != UdpIp)
            || record->Opcode is not (10 or 11 or 26 or 27)
            || record->UserDataLength < 8 || record->UserData == 0)
        {
            return;
        }

        // The network event contains the owning PID. The ETW event header may name a system thread.
        var payload = (uint*)record->UserData;
        int pid = (int)payload[0];
        uint bytes = payload[1];
        bool send = record->Opcode is 10 or 26;
        lock (counterLock)
        {
            if (!counters.TryGetValue(pid, out var value) || record->Timestamp < value.ProcessStart)
                return;

            counters[pid] = send
                ? value with { SentBytes = value.SentBytes + bytes }
                : value with { ReceivedBytes = value.ReceivedBytes + bytes };
        }
    }

    private void StopSession()
    {
        if (session != 0)
        {
            var props = CreateProperties();
            ControlTrace(session, null, ref props, Stop);
            session = 0;
        }

        if (trace != InvalidTrace)
        {
            CloseTrace(trace);
            trace = InvalidTrace;
        }

        consumer?.Wait(TimeSpan.FromSeconds(1));
        consumer = null;
        lock (counterLock)
            counters.Clear();
        previousLoss = 0;
    }

    public void Dispose() => StopSession();

    // x64 layouts from evntrace.h / evntcons.h. Unused native fields remain zeroed.
    [StructLayout(LayoutKind.Explicit, Size = 632)]
    private struct TraceProperties
    {
        [FieldOffset(0)] public uint TotalSize;
        [FieldOffset(24)] public Guid SessionId;
        [FieldOffset(40)] public uint ClientContext;
        [FieldOffset(44)] public uint WnodeFlags;
        [FieldOffset(48)] public uint BufferSize;
        [FieldOffset(64)] public uint LogFileMode;
        [FieldOffset(68)] public uint FlushTimer;
        [FieldOffset(72)] public uint EnableFlags;
        [FieldOffset(88)] public uint EventsLost;
        [FieldOffset(100)] public uint RealTimeBuffersLost;
        [FieldOffset(116)] public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Explicit, Size = 448)]
    private struct TraceLogfile
    {
        [FieldOffset(8)] public nint LoggerName;
        [FieldOffset(28)] public uint ProcessTraceMode;
        [FieldOffset(424)] public nint EventRecordCallback;
    }

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    private struct EventRecord
    {
        [FieldOffset(16)] public long Timestamp;
        [FieldOffset(24)] public Guid ProviderId;
        [FieldOffset(42)] public byte Version;
        [FieldOffset(45)] public byte Opcode;
        [FieldOffset(86)] public ushort UserDataLength;
        [FieldOffset(96)] public nint UserData;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private unsafe delegate void RecordCallback(EventRecord* record);

    [LibraryImport("advapi32.dll", EntryPoint = "StartTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint StartTrace(out ulong handle, string name, ref TraceProperties properties);

    [LibraryImport("advapi32.dll", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ControlTrace(ulong handle, string? name, ref TraceProperties properties, uint action);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
    private static partial ulong OpenTrace(ref TraceLogfile logfile);

    [LibraryImport("advapi32.dll", EntryPoint = "ProcessTrace")]
    private static partial uint ProcessTrace(in ulong trace, uint count, nint startTime, nint endTime);

    [LibraryImport("advapi32.dll", EntryPoint = "CloseTrace")]
    private static partial uint CloseTrace(ulong trace);
}
