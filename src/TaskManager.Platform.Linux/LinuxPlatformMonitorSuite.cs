using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager.Platform.Linux;

[SupportedOSPlatform("linux")]
public sealed class LinuxPlatformMonitorSuite : IPlatformMonitorSuite
{
    public string PlatformName => "Linux (/proc + sysfs + systemd)";
    public IProcessProvider Processes { get; } = new LinuxProcessProvider();
    public IPerformanceProvider Performance { get; } = new LinuxPerformanceProvider();
    public IWindowProvider Windows { get; } = new LinuxWindowProvider();
    public IServiceProviderBackend Services { get; } = new LinuxServiceProvider();
    public INetworkProvider Network { get; } = new CrossPlatformNetworkProvider();
    public IProcessAcceleratorProvider Accelerators { get; } = new LinuxAcceleratorProvider();
    public IProcessNetworkProvider ProcessNetwork { get; } = new LinuxProcessNetworkProvider();
    public IUserSessionProvider Users { get; } = new LinuxUserSessionProvider();
}

[SupportedOSPlatform("linux")]
internal static class LinuxNative
{
    public const int PRIO_PROCESS = 0;
    public const int _SC_CLK_TCK = 2;
    public const int _SC_PAGESIZE = 30;

    [DllImport("libc", SetLastError = true)]
    public static extern uint geteuid();

    [DllImport("libc", SetLastError = true)]
    public static extern nint sysconf(int name);

    [DllImport("libc", SetLastError = true)]
    public static extern int setpriority(int which, uint who, int prio);

    [DllImport("libc", SetLastError = true)]
    public static extern int sched_getaffinity(int pid, nuint cpusetsize, ref ulong mask);

    [DllImport("libc", SetLastError = true)]
    public static extern int sched_setaffinity(int pid, nuint cpusetsize, ref ulong mask);
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxProcessProvider : IProcessProvider
{
    private readonly long _clockTicksPerSec;
    private readonly long _pageSize;
    private readonly Dictionary<uint, string> _uidMap = new();
    private DateTime _uidMapLoadedAt = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, bool> _elf32Cache = new(StringComparer.Ordinal);

    public LinuxProcessProvider()
    {
        long hz = LinuxNative.sysconf(LinuxNative._SC_CLK_TCK);
        _clockTicksPerSec = hz > 0 ? hz : 100;
        long ps = LinuxNative.sysconf(LinuxNative._SC_PAGESIZE);
        _pageSize = ps > 0 ? ps : 4096;
    }

    public bool IsElevated => LinuxNative.geteuid() == 0;
    public string CurrentUserName => Environment.UserName;

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers)
    {
        RefreshPasswdCacheIfNeeded();
        var list = new List<ProcessRawSample>(256);
        string currentUser = CurrentUserName;

        string[] dirs;
        try { dirs = Directory.GetDirectories("/proc"); }
        catch { return list; }

        foreach (var dir in dirs)
        {
            var span = Path.GetFileName(dir.AsSpan());
            if (!int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
                continue;

            try
            {
                string statPath = $"{dir}/stat";
                if (!File.Exists(statPath)) continue;
                string statText = File.ReadAllText(statPath);

                int lParen = statText.IndexOf('(');
                int rParen = statText.LastIndexOf(')');
                if (lParen < 0 || rParen <= lParen) continue;

                string comm = statText[(lParen + 1)..rParen];
                string[] fields = statText[(rParen + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 22) continue;

                // fields[0]=state, [1]=ppid, [3]=session, [7]=minflt, [9]=majflt, [11]=utime, [12]=stime, [15]=priority, [16]=nice, [17]=num_threads, [20]=vsize, [21]=rss
                int ppid = ParseInt(fields[1]);
                int sessionId = ParseInt(fields[3]);
                long minFlt = ParseLong(fields[7]);
                long majFlt = ParseLong(fields[9]);
                long utime = ParseLong(fields[11]);
                long stime = ParseLong(fields[12]);
                int nice = ParseInt(fields[16]);
                int threads = Math.Max(1, ParseInt(fields[17]));
                long vsize = ParseLong(fields[20]);
                long rssBytes = ParseLong(fields[21]) * _pageSize;

                ReadStatusFile($"{dir}/status", out uint uid, out long vmHwmKb, out long rssAnonKb, out long vmSwapKb);
                string userName = _uidMap.TryGetValue(uid, out var mappedUser) ? mappedUser : uid.ToString(CultureInfo.InvariantCulture);

                if (!includeAllUsers && !string.Equals(userName, currentUser, StringComparison.Ordinal))
                    continue;

                long privBytes = ReadPrivateWorkingSet($"{dir}/smaps_rollup", rssAnonKb * 1024, rssBytes);
                long peakWs = vmHwmKb > 0 ? vmHwmKb * 1024 : rssBytes;
                long commitBytes = rssAnonKb > 0 ? (rssAnonKb + vmSwapKb) * 1024 : vsize;

                ReadIoCounters($"{dir}/io", out long ioReads, out long ioWrites, out long ioReadBytes, out long ioWriteBytes, out long rchar, out long wchar);
                long ioOtherBytes = Math.Max(0, (rchar - ioReadBytes) + (wchar - ioWriteBytes));

                int handles = CountDirectoryEntriesSafe($"{dir}/fd");
                string exePath = ReadSymlinkSafe($"{dir}/exe");
                string cmdLine = ReadCmdLineSafe($"{dir}/cmdline", comm);
                bool is32Bit = Environment.Is64BitOperatingSystem && !string.IsNullOrEmpty(exePath) && IsElf32(exePath);

                var cpuSeconds = (double)(utime + stime) / _clockTicksPerSec;

                list.Add(new ProcessRawSample
                {
                    Pid = pid,
                    ProcessStart = ParseLong(fields[19]),
                    ParentPid = ppid,
                    ImageName = comm,
                    Is32BitOn64BitOs = is32Bit,
                    IsSystemIdle = false,
                    IsCriticalSystemProcess = pid == 1 || pid == 2 || comm is "systemd" or "init" or "kthreadd",
                    UserName = userName,
                    SessionId = sessionId,
                    TotalCpuTime = TimeSpan.FromSeconds(cpuSeconds),
                    BasePriority = MapNiceToPriority(nice),
                    WorkingSetBytes = rssBytes,
                    PeakWorkingSetBytes = Math.Max(peakWs, rssBytes),
                    PrivateWorkingSetBytes = privBytes,
                    CommitSizeBytes = commitBytes,
                    PagedPoolBytes = 0,
                    NonPagedPoolBytes = 0,
                    PageFaults = minFlt + majFlt,
                    Handles = handles,
                    Threads = threads,
                    UserObjects = null,
                    GdiObjects = null,
                    IoReads = ioReads,
                    IoWrites = ioWrites,
                    IoOther = 0,
                    IoReadBytes = ioReadBytes,
                    IoWriteBytes = ioWriteBytes,
                    IoOtherBytes = ioOtherBytes,
                    ImagePathName = exePath,
                    CommandLine = cmdLine,
                    UacVirtualization = UacVirtualizationState.NotApplicable,
                    Description = string.IsNullOrEmpty(exePath) ? $"[{comm}]" : comm,
                    Dep = DepState.Enabled // NX/XD bit active on modern 64-bit Linux
                });
            }
            catch
            {
                // Process exited mid-read
            }
        }

        return list;
    }

    public OperationResult TerminateProcess(int pid, bool killTree)
    {
        if (pid <= 2 || pid == Environment.ProcessId)
            return new OperationResult(false, Localizer.Instance["Dlg_CriticalBlock_Title"], IsCriticalProcess: true);

        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(killTree);
            return new OperationResult(true, "OK");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message, RequiresElevation: !IsElevated);
        }
    }

    public OperationResult SetPriority(int pid, ProcessPriorityLevel priority)
    {
        int nice = priority switch
        {
            ProcessPriorityLevel.Realtime => -20,
            ProcessPriorityLevel.High => -10,
            ProcessPriorityLevel.AboveNormal => -5,
            ProcessPriorityLevel.Normal => 0,
            ProcessPriorityLevel.BelowNormal => 5,
            ProcessPriorityLevel.Low => 19,
            _ => 0
        };

        int rc = LinuxNative.setpriority(LinuxNative.PRIO_PROCESS, (uint)pid, nice);
        return rc == 0
            ? new OperationResult(true, "OK")
            : new OperationResult(false, $"errno {Marshal.GetLastPInvokeError()}", RequiresElevation: nice < 0 && !IsElevated);
    }

    public ProcessorAffinityInfo? GetAffinity(int pid)
    {
        int cpus = Math.Clamp(Environment.ProcessorCount, 1, 64);
        ulong mask = 0;
        if (LinuxNative.sched_getaffinity(pid, sizeof(ulong), ref mask) == 0 && mask != 0)
            return new ProcessorAffinityInfo(1, 0, cpus, mask);

        ulong full = cpus == 64 ? ulong.MaxValue : ((1UL << cpus) - 1UL);
        return new ProcessorAffinityInfo(1, 0, cpus, full);
    }

    public OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask)
    {
        if (affinityMask == 0)
            return new OperationResult(false, "Affinity mask cannot be zero.");

        ulong mask = affinityMask;
        int rc = LinuxNative.sched_setaffinity(pid, sizeof(ulong), ref mask);
        return rc == 0
            ? new OperationResult(true, "OK")
            : new OperationResult(false, $"errno {Marshal.GetLastPInvokeError()}");
    }

    public OperationResult SetUacVirtualization(int pid, bool enabled)
        => new(false, Localizer.Instance["Val_NA"]);

    public OperationResult CreateDumpFile(int pid, string processName)
    {
        string safeName = string.Concat(processName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = $"pid_{pid}";
        string dumpBase = Path.Combine(Path.GetTempPath(), $"{safeName}_{pid}");

        try
        {
            // Try gcore if installed; otherwise capture /proc/<pid>/maps + status diagnostic snapshot
            var psi = new ProcessStartInfo("gcore", $"-o \"{dumpBase}\" {pid}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var p = Process.Start(psi);
            if (p is not null)
            {
                p.WaitForExit(8000);
                string expected = $"{dumpBase}.{pid}";
                if (File.Exists(expected))
                    return new OperationResult(true, expected);
            }
        }
        catch { }

        try
        {
            string fallbackPath = $"{dumpBase}.DMP";
            var sb = new StringBuilder();
            sb.AppendLine($"Linux Process Diagnostic Dump — PID {pid} ({processName}) — {DateTimeOffset.Now:O}");
            if (File.Exists($"/proc/{pid}/status")) sb.AppendLine(File.ReadAllText($"/proc/{pid}/status"));
            if (File.Exists($"/proc/{pid}/maps")) sb.AppendLine(File.ReadAllText($"/proc/{pid}/maps"));
            File.WriteAllText(fallbackPath, sb.ToString());
            return new OperationResult(true, fallbackPath);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult OpenFileLocation(string imagePath)
    {
        var dir = string.IsNullOrEmpty(imagePath) ? null : Path.GetDirectoryName(imagePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return new OperationResult(false, "Directory unavailable.");

        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", $"\"{dir}\"") { UseShellExecute = false });
            return new OperationResult(true, dir);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult OpenFileProperties(string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
            return new OperationResult(false, "File unavailable.");

        var fi = new FileInfo(imagePath);
        return new OperationResult(true, $"{fi.FullName}\nSize: {fi.Length:N0} B\nModified: {fi.LastWriteTime:G}");
    }

    public OperationResult RestartElevated(string[] args)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return new OperationResult(false, "Executable path unavailable.");

        try
        {
            Process.Start(new ProcessStartInfo("pkexec", $"\"{exe}\" --all-users") { UseShellExecute = false });
            return new OperationResult(true, "pkexec");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    private void RefreshPasswdCacheIfNeeded()
    {
        if ((DateTime.UtcNow - _uidMapLoadedAt).TotalSeconds < 30 && _uidMap.Count > 0)
            return;

        _uidMapLoadedAt = DateTime.UtcNow;
        try
        {
            if (!File.Exists("/etc/passwd")) return;
            foreach (var line in File.ReadLines("/etc/passwd"))
            {
                if (string.IsNullOrWhiteSpace(line) || line[0] == '#') continue;
                var parts = line.Split(':');
                if (parts.Length >= 3 && uint.TryParse(parts[2], out uint uid))
                    _uidMap[uid] = parts[0];
            }
        }
        catch { }
    }

    private bool IsElf32(string exePath)
    {
        return _elf32Cache.GetOrAdd(exePath, static path =>
        {
            try
            {
                Span<byte> hdr = stackalloc byte[5];
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Read(hdr) == 5 && hdr[0] == 0x7F && hdr[1] == (byte)'E' && hdr[2] == (byte)'L' && hdr[3] == (byte)'F')
                    return hdr[4] == 1; // ELFCLASS32
            }
            catch { }
            return false;
        });
    }

    private static void ReadStatusFile(string path, out uint uid, out long vmHwmKb, out long rssAnonKb, out long vmSwapKb)
    {
        uid = 0; vmHwmKb = 0; rssAnonKb = 0; vmSwapKb = 0;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    var parts = line[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0) uint.TryParse(parts[0], out uid);
                }
                else if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
                    vmHwmKb = ParseKbLine(line);
                else if (line.StartsWith("RssAnon:", StringComparison.Ordinal))
                    rssAnonKb = ParseKbLine(line);
                else if (line.StartsWith("VmSwap:", StringComparison.Ordinal))
                    vmSwapKb = ParseKbLine(line);
            }
        }
        catch { }
    }

    private static long ReadPrivateWorkingSet(string smapsRollupPath, long fallbackAnonBytes, long fallbackRssBytes)
    {
        try
        {
            if (File.Exists(smapsRollupPath))
            {
                long privClean = 0, privDirty = 0;
                foreach (var line in File.ReadLines(smapsRollupPath))
                {
                    if (line.StartsWith("Private_Clean:", StringComparison.Ordinal))
                        privClean = ParseKbLine(line) * 1024;
                    else if (line.StartsWith("Private_Dirty:", StringComparison.Ordinal))
                        privDirty = ParseKbLine(line) * 1024;
                }
                if (privClean + privDirty > 0)
                    return privClean + privDirty;
            }
        }
        catch { }

        return fallbackAnonBytes > 0 ? fallbackAnonBytes : fallbackRssBytes;
    }

    private static void ReadIoCounters(string ioPath, out long syscr, out long syscw, out long readBytes, out long writeBytes, out long rchar, out long wchar)
    {
        syscr = syscw = readBytes = writeBytes = rchar = wchar = 0;
        try
        {
            if (!File.Exists(ioPath)) return;
            foreach (var line in File.ReadLines(ioPath))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line.AsSpan(0, colon);
                long val = ParseLong(line.AsSpan(colon + 1).Trim());
                if (key.SequenceEqual("rchar")) rchar = val;
                else if (key.SequenceEqual("wchar")) wchar = val;
                else if (key.SequenceEqual("syscr")) syscr = val;
                else if (key.SequenceEqual("syscw")) syscw = val;
                else if (key.SequenceEqual("read_bytes")) readBytes = val;
                else if (key.SequenceEqual("write_bytes")) writeBytes = val;
            }
        }
        catch { }
    }

    private static int CountDirectoryEntriesSafe(string path)
    {
        try { return Directory.EnumerateFileSystemEntries(path).Count(); }
        catch { return 0; }
    }

    private static string ReadSymlinkSafe(string path)
    {
        try { return File.ResolveLinkTarget(path, false)?.FullName ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static string ReadCmdLineSafe(string path, string fallback)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return fallback;
            for (int i = 0; i < bytes.Length; i++)
                if (bytes[i] == 0) bytes[i] = (byte)' ';
            return Encoding.UTF8.GetString(bytes).Trim();
        }
        catch
        {
            return fallback;
        }
    }

    internal static long ParseKbLine(string line)
    {
        int colon = line.IndexOf(':');
        if (colon < 0) return 0;
        var span = line.AsSpan(colon + 1).Trim();
        int sp = span.IndexOf(' ');
        if (sp > 0) span = span[..sp];
        return long.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
    }

    private static int ParseInt(ReadOnlySpan<char> s)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static long ParseLong(ReadOnlySpan<char> s)
        => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

    private static ProcessPriorityLevel MapNiceToPriority(int nice) => nice switch
    {
        <= -15 => ProcessPriorityLevel.Realtime,
        <= -8 => ProcessPriorityLevel.High,
        <= -1 => ProcessPriorityLevel.AboveNormal,
        0 => ProcessPriorityLevel.Normal,
        <= 10 => ProcessPriorityLevel.BelowNormal,
        _ => ProcessPriorityLevel.Low
    };
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxPerformanceProvider : IPerformanceProvider
{
    public SystemPerformanceRawSample GetSystemPerformance()
    {
        var cores = new List<LogicalCoreRawTimes>();
        try
        {
            foreach (var line in File.ReadLines("/proc/stat"))
            {
                if (!line.StartsWith("cpu", StringComparison.Ordinal) || line.StartsWith("cpu ", StringComparison.Ordinal))
                    continue;

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 8) continue;
                if (!int.TryParse(parts[0].AsSpan(3), out int coreIdx)) continue;

                ulong user = ParseU64(parts[1]) + ParseU64(parts[2]); // user + nice
                ulong sys = ParseU64(parts[3]) + ParseU64(parts[6]) + ParseU64(parts[7]); // system + irq + softirq
                ulong idle = ParseU64(parts[4]) + ParseU64(parts[5]); // idle + iowait
                cores.Add(new LogicalCoreRawTimes(coreIdx / 64, coreIdx % 64, idle, sys, user));
            }
        }
        catch { }

        if (cores.Count == 0)
            cores.Add(new LogicalCoreRawTimes(0, 0, 100, 0, 0));

        long memTotalKb = 0, memFreeKb = 0, memAvailKb = 0, buffersKb = 0, cachedKb = 0;
        long sReclaimableKb = 0, sUnreclaimKb = 0, dirtyKb = 0, writebackKb = 0;
        long commitLimitKb = 0, committedAsKb = 0, swapTotalKb = 0;

        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) memTotalKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("MemFree:", StringComparison.Ordinal)) memFreeKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) memAvailKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("Buffers:", StringComparison.Ordinal)) buffersKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("Cached:", StringComparison.Ordinal)) cachedKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("SReclaimable:", StringComparison.Ordinal)) sReclaimableKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("SUnreclaim:", StringComparison.Ordinal)) sUnreclaimKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("Dirty:", StringComparison.Ordinal)) dirtyKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("Writeback:", StringComparison.Ordinal)) writebackKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("CommitLimit:", StringComparison.Ordinal)) commitLimitKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("Committed_AS:", StringComparison.Ordinal)) committedAsKb = LinuxProcessProvider.ParseKbLine(line);
                else if (line.StartsWith("SwapTotal:", StringComparison.Ordinal)) swapTotalKb = LinuxProcessProvider.ParseKbLine(line);
            }
        }
        catch { }

        long totalMb = memTotalKb / 1024;
        long freeMb = memFreeKb / 1024;
        long totalCacheMb = (buffersKb + cachedKb + sReclaimableKb) / 1024;
        long modifiedMb = (dirtyKb + writebackKb) / 1024;
        long standbyMb = Math.Max(0, totalCacheMb - modifiedMb);
        long availMb = memAvailKb > 0 ? memAvailKb / 1024 : (standbyMb + freeMb);
        long inUseMb = Math.Max(0, totalMb - modifiedMb - standbyMb - freeMb);

        long handles = 0;
        try
        {
            if (File.Exists("/proc/sys/fs/file-nr"))
            {
                var p = File.ReadAllText("/proc/sys/fs/file-nr").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length > 0) long.TryParse(p[0], out handles);
            }
        }
        catch { }

        int procs = 0, threads = 0;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out _)) continue;
                procs++;
                threads += Math.Max(1, SafeCountDir($"{dir}/task"));
            }
        }
        catch { }

        TimeSpan uptime = TimeSpan.Zero;
        try
        {
            var upParts = File.ReadAllText("/proc/uptime").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (upParts.Length > 0 && double.TryParse(upParts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                uptime = TimeSpan.FromSeconds(sec);
        }
        catch { }

        long commitLimMb = commitLimitKb > 0 ? commitLimitKb / 1024 : (memTotalKb + swapTotalKb) / 1024;
        long commitCurMb = committedAsKb > 0 ? committedAsKb / 1024 : inUseMb;

        return new SystemPerformanceRawSample
        {
            Cores = cores,
            InstalledPhysicalMb = totalMb,
            TotalPhysicalMb = totalMb,
            CachedMb = totalCacheMb,
            AvailableMb = availMb,
            FreeMb = freeMb,
            InUseMb = inUseMb,
            ModifiedMb = modifiedMb,
            StandbyMb = standbyMb,
            HardwareReservedMb = 0,
            KernelPagedMb = sReclaimableKb / 1024,
            KernelNonPagedMb = sUnreclaimKb / 1024,
            TotalHandles = handles,
            TotalThreads = threads,
            TotalProcesses = procs,
            UpTime = uptime,
            CommitCurrentMb = commitCurMb,
            CommitLimitMb = commitLimMb
        };
    }

    private static ulong ParseU64(string s)
        => ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong v) ? v : 0;

    private static int SafeCountDir(string path)
    {
        try { return Directory.EnumerateDirectories(path).Count(); }
        catch { return 1; }
    }
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxWindowProvider : IWindowProvider
{
    public IReadOnlyList<AppWindowInfo> GetApplicationWindows()
    {
        var list = new List<AppWindowInfo>();
        try
        {
            // Query wmctrl -lp if present in X11/XWayland desktop
            var output = LinuxCmdHelper.RunCapture("wmctrl", "-lp", 800);
            if (!string.IsNullOrWhiteSpace(output))
            {
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    // Format: 0x03600003  0 12345  hostname Window Title
                    var parts = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5) continue;
                    nint hwnd = parts[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                                long.TryParse(parts[0].AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex)
                        ? (nint)hex
                        : 0;
                    int.TryParse(parts[2], out int pid);
                    if (pid == Environment.ProcessId) continue;
                    string title = parts[4].Trim();
                    if (string.IsNullOrEmpty(title)) continue;
                    list.Add(new AppWindowInfo(hwnd, title, AppWindowStatus.Running, pid, string.Empty));
                }
            }
        }
        catch { }

        return list;
    }

    public OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung)
    {
        if (windowHandle != nint.Zero)
        {
            LinuxCmdHelper.RunCapture("wmctrl", $"-ic 0x{windowHandle:x}", 1000);
            if (!forceIfHung) return new OperationResult(true, "OK");
        }

        if (ownerPid > 2)
        {
            try
            {
                using var p = Process.GetProcessById(ownerPid);
                p.Kill();
                return new OperationResult(true, "OK");
            }
            catch (Exception ex)
            {
                return new OperationResult(false, ex.Message);
            }
        }
        return new OperationResult(false, "Unable to close window.");
    }

    public OperationResult SwitchToWindow(nint windowHandle)
    {
        if (windowHandle == nint.Zero) return new OperationResult(false, "No window handle.");
        LinuxCmdHelper.RunCapture("wmctrl", $"-ia 0x{windowHandle:x}", 1000);
        return new OperationResult(true, "OK");
    }

    public OperationResult BringToFront(nint windowHandle) => SwitchToWindow(windowHandle);

    public OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode)
    {
        if (windowHandles.Count == 0) return new OperationResult(false, "No windows selected.");
        if (mode == WindowArrangeMode.BringToFront) return BringToFront(windowHandles[0]);

        foreach (var h in windowHandles)
        {
            string flag = mode switch
            {
                WindowArrangeMode.Maximize => "-b add,maximized_vert,maximized_horz",
                WindowArrangeMode.Minimize => "-b add,hidden",
                _ => "-b remove,maximized_vert,maximized_horz"
            };
            LinuxCmdHelper.RunCapture("wmctrl", $"-ir 0x{h:x} {flag}", 800);
        }
        return new OperationResult(true, "OK");
    }

    public OperationResult StartNewTask(string command, bool runAsAdmin)
    {
        if (string.IsNullOrWhiteSpace(command)) return new OperationResult(false, "Empty command.");
        try
        {
            var psi = runAsAdmin
                ? new ProcessStartInfo("pkexec", command) { UseShellExecute = false }
                : new ProcessStartInfo("/bin/sh", $"-c \"{command.Replace("\"", "\\\"")}\"") { UseShellExecute = false };
            Process.Start(psi);
            return new OperationResult(true, command);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult OpenSystemTerminal()
    {
        string[] candidates = ["x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "xterm"];
        foreach (var term in candidates)
        {
            try
            {
                Process.Start(new ProcessStartInfo(term) { UseShellExecute = false });
                return new OperationResult(true, term);
            }
            catch { }
        }
        return new OperationResult(false, "No X11/Wayland terminal emulator found.");
    }
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxServiceProvider : IServiceProviderBackend
{
    private List<ServiceInfo> _cached = [];
    private DateTime _lastRefresh = DateTime.MinValue;

    public IReadOnlyList<ServiceInfo> GetServices()
    {
        if ((DateTime.UtcNow - _lastRefresh).TotalSeconds < 4 && _cached.Count > 0)
            return _cached;

        _lastRefresh = DateTime.UtcNow;
        var list = new List<ServiceInfo>();

        var output = LinuxCmdHelper.RunCapture("systemctl", "list-units --type=service --all --no-legend --no-pager", 1500);
        if (!string.IsNullOrWhiteSpace(output))
        {
            foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.TrimStart(' ', '●', '*');
                var parts = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4) continue;

                string unit = parts[0].EndsWith(".service", StringComparison.Ordinal)
                    ? parts[0][..^8]
                    : parts[0];
                string active = parts[2];
                string sub = parts[3];
                string desc = parts.Length >= 5 ? parts[4].Trim() : unit;

                var status = sub switch
                {
                    "running" => ServiceRunStatus.Running,
                    "start-pre" or "start" => ServiceRunStatus.StartPending,
                    "stop" or "stop-sigterm" => ServiceRunStatus.StopPending,
                    _ => active == "active" ? ServiceRunStatus.Running : ServiceRunStatus.Stopped
                };

                int? pid = status == ServiceRunStatus.Running ? ReadCgroupMainPid(parts[0]) : null;
                list.Add(new ServiceInfo(unit, pid, desc, status, "system.slice"));
            }
        }

        _cached = list;
        return list;
    }

    public OperationResult StartService(string serviceName)
        => RunSystemctlAction("start", serviceName);

    public OperationResult StopService(string serviceName)
        => RunSystemctlAction("stop", serviceName);

    public OperationResult OpenNativeServicesManager()
    {
        return new LinuxWindowProvider().StartNewTask("x-terminal-emulator -e systemctl --type=service", false);
    }

    private OperationResult RunSystemctlAction(string action, string serviceName)
    {
        _lastRefresh = DateTime.MinValue;
        string cmd = LinuxNative.geteuid() == 0 ? "systemctl" : "pkexec";
        string args = LinuxNative.geteuid() == 0 ? $"{action} {serviceName}.service" : $"systemctl {action} {serviceName}.service";
        var (_, err, code) = LinuxCmdHelper.RunFull(cmd, args, 8000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, err, RequiresElevation: true);
    }

    private static int? ReadCgroupMainPid(string unitFile)
    {
        try
        {
            string cgroupProcs = $"/sys/fs/cgroup/system.slice/{unitFile}/cgroup.procs";
            if (File.Exists(cgroupProcs))
            {
                var first = File.ReadLines(cgroupProcs).FirstOrDefault();
                if (int.TryParse(first, out int pid) && pid > 0) return pid;
            }
        }
        catch { }
        return null;
    }
}

[SupportedOSPlatform("linux")]
internal sealed class LinuxUserSessionProvider : IUserSessionProvider
{
    public IReadOnlyList<UserSessionInfo> GetUserSessions()
    {
        var list = new List<UserSessionInfo>();
        var output = LinuxCmdHelper.RunCapture("who", "-u", 1000);
        if (!string.IsNullOrWhiteSpace(output))
        {
            int idx = 1;
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                string user = parts[0];
                string tty = parts[1];
                string client = line.Contains('(') ? line[(line.LastIndexOf('(') + 1)..].TrimEnd(')') : string.Empty;
                list.Add(new UserSessionInfo(
                    user,
                    idx++,
                    Localizer.Instance.Language == AppLanguage.Russian ? "Активен" : "Active",
                    client,
                    tty,
                    string.Equals(user, Environment.UserName, StringComparison.Ordinal)));
            }
        }

        if (list.Count == 0)
        {
            list.Add(new UserSessionInfo(
                Environment.UserName,
                1,
                Localizer.Instance.Language == AppLanguage.Russian ? "Активен" : "Active",
                string.Empty,
                "tty / WSL",
                true));
        }

        return list;
    }

    public OperationResult DisconnectSession(int sessionId)
        => new(false, "Session disconnect requires systemd-logind seat support.");

    public OperationResult LogoffSession(int sessionId)
    {
        var (_, err, code) = LinuxCmdHelper.RunFull("loginctl", $"terminate-session {sessionId}", 3000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, err, RequiresElevation: true);
    }

    public OperationResult SendMessage(int sessionId, string title, string message)
    {
        var (_, _, code) = LinuxCmdHelper.RunFull("notify-send", $"\"{title}\" \"{message}\"", 2000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, "notify-send unavailable");
    }

    public OperationResult ConnectSession(int sessionId) => new(false, Localizer.Instance["Val_NA"]);
    public OperationResult RemoteControlSession(int sessionId) => new(false, Localizer.Instance["Val_NA"]);
}

internal static class LinuxCmdHelper
{
    public static string RunCapture(string fileName, string args, int timeoutMs)
        => RunFull(fileName, args, timeoutMs).StdOut;

    public static (string StdOut, string StdErr, int ExitCode) RunFull(string fileName, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return (string.Empty, "Failed to start", -1);
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(timeoutMs);
            return (stdout, stderr, p.HasExited ? p.ExitCode : -1);
        }
        catch (Exception ex)
        {
            return (string.Empty, ex.Message, -1);
        }
    }
}
