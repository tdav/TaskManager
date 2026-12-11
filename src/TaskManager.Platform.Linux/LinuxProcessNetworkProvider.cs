using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Models;

namespace TaskManager.Platform.Linux;

[SupportedOSPlatform("linux")]
internal sealed partial class LinuxProcessNetworkProvider : IProcessNetworkProvider
{
    private const int NoEntry = 2;
    private const string LibBpf = "libbpf.so.1";
    private readonly List<nint> links = [];
    private nint bpfObject;
    private int mapFd = -1;
    private ProcessNetworkState? startupFailure;

    public ProcessNetworkSample Sample(IReadOnlyList<ProcessRawSample> processes)
    {
        if (startupFailure is { } unavailable)
            return new(unavailable);

        if (mapFd < 0)
        {
            var state = Open();
            if (state != ProcessNetworkState.Available)
            {
                startupFailure = state;
                Dispose();
                return new(state);
            }
        }

        var counters = new Dictionary<int, ProcessNetworkCounter>(processes.Count);
        foreach (var process in processes)
        {
            if (process.Pid <= 0 || process.ProcessStart < 0)
                continue;

            var key = new ProcessKey { Pid = process.Pid, StartTicks = process.ProcessStart };
            if (Lookup(mapFd, in key, out var value) != 0)
            {
                if (Marshal.GetLastPInvokeError() != NoEntry)
                    return new(ProcessNetworkState.Waiting);
                value = default;
            }

            counters[process.Pid] = new(process.ProcessStart, value.Sent, value.Received);
        }

        return new(ProcessNetworkState.Available,
            Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, counters);
    }

    private ProcessNetworkState Open()
    {
        var objectPath = Path.Combine(AppContext.BaseDirectory, "process-network.bpf.o");
        // Kernel task IDs are in the initial PID namespace, as are the release monitor's /proc IDs.
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !File.Exists(objectPath)
            || LinuxNative.sysconf(LinuxNative._SC_CLK_TCK) != 100
            || new FileInfo("/proc/self/ns/pid").LinkTarget != "pid:[4026531836]"
            || !UsesHostBootTime() || !File.Exists("/sys/kernel/btf/vmlinux"))
        {
            return ProcessNetworkState.Unsupported;
        }

        try
        {
            nint handle = OpenFile(objectPath, 0);
            int result = GetPointerError(handle);
            if (result != 0)
                return Failure(result);

            bpfObject = handle;
            result = Load(bpfObject);
            if (result != 0)
                return Failure(result);

            for (nint prog = NextProgram(bpfObject, 0); prog != 0; prog = NextProgram(bpfObject, prog))
            {
                nint link = Attach(prog);
                result = GetPointerError(link);
                if (result != 0)
                    return Failure(result);
                links.Add(link);
            }

            mapFd = FindMapFd(bpfObject, "process_counters");
            return mapFd >= 0 ? ProcessNetworkState.Available : Failure(mapFd);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return ProcessNetworkState.Unsupported;
        }
    }

    private static bool UsesHostBootTime()
    {
        const string offsetsFile = "/proc/self/timens_offsets";
        try
        {
            foreach (string line in File.ReadLines(offsetsFile))
            {
                var values = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (values.Length == 3 && values[0] == "boottime")
                    return values[1] == "0" && values[2] == "0";
            }
        }
        catch (FileNotFoundException)
        {
            return true; // Kernels without time namespaces report the host boottime.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static int GetPointerError(nint pointer) => pointer == 0
        ? -Math.Max(1, Marshal.GetLastPInvokeError()) : (int)GetError(pointer);

    private static ProcessNetworkState Failure(int error) => error is -1 or -13
        ? ProcessNetworkState.AccessDenied : ProcessNetworkState.Unsupported;

    public void Dispose()
    {
        foreach (nint link in links)
            DestroyLink(link);
        links.Clear();
        if (bpfObject != 0)
            Close(bpfObject);
        bpfObject = 0;
        mapFd = -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessKey
    {
        public int Pid;
        public int Reserved;
        public long StartTicks;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NetworkCounter
    {
        public ulong Sent;
        public ulong Received;
    }

    [LibraryImport(LibBpf, EntryPoint = "bpf_object__open_file", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint OpenFile(string path, nint options);

    [LibraryImport(LibBpf, EntryPoint = "libbpf_get_error")]
    private static partial nint GetError(nint pointer);

    [LibraryImport(LibBpf, EntryPoint = "bpf_object__load")]
    private static partial int Load(nint handle);

    [LibraryImport(LibBpf, EntryPoint = "bpf_object__next_program")]
    private static partial nint NextProgram(nint handle, nint previous);

    [LibraryImport(LibBpf, EntryPoint = "bpf_program__attach", SetLastError = true)]
    private static partial nint Attach(nint program);

    [LibraryImport(LibBpf, EntryPoint = "bpf_object__find_map_fd_by_name", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int FindMapFd(nint handle, string name);

    [LibraryImport(LibBpf, EntryPoint = "bpf_map_lookup_elem", SetLastError = true)]
    private static partial int Lookup(int map, in ProcessKey key, out NetworkCounter value);

    [LibraryImport(LibBpf, EntryPoint = "bpf_link__destroy")]
    private static partial int DestroyLink(nint link);

    [LibraryImport(LibBpf, EntryPoint = "bpf_object__close")]
    private static partial void Close(nint handle);
}
