using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager.Platform.MacOS;

[SupportedOSPlatform("macos")]
public sealed class MacPlatformMonitorSuite : IPlatformMonitorSuite
{
    public string PlatformName => "macOS (Darwin / libSystem + launchd)";
    public IProcessProvider Processes { get; } = new MacProcessProvider();
    public IPerformanceProvider Performance { get; } = new MacPerformanceProvider();
    public IWindowProvider Windows { get; } = new MacWindowProvider();
    public IServiceProviderBackend Services { get; } = new MacServiceProvider();
    public INetworkProvider Network { get; } = new CrossPlatformNetworkProvider();
    public IProcessAcceleratorProvider Accelerators { get; } = new MacAcceleratorProvider();
    public IProcessNetworkProvider ProcessNetwork { get; } = new MacProcessNetworkProvider();
    public IUserSessionProvider Users { get; } = new MacUserSessionProvider();
}

[SupportedOSPlatform("macos")]
internal static class MacNative
{
    public const int PRIO_PROCESS = 0;
    public const int RUSAGE_INFO_V2 = 2;
    public const int HOST_VM_INFO64 = 4;
    public const int PROCESSOR_CPU_LOAD_INFO = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct MacTimeVal
    {
        public nint tv_sec;
        public int tv_usec;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct vm_statistics64
    {
        public uint free_count;
        public uint active_count;
        public uint inactive_count;
        public uint wire_count;
        public ulong zero_fill_count;
        public ulong reactivations;
        public ulong pageins;
        public ulong pageouts;
        public ulong faults;
        public ulong cow_faults;
        public ulong lookups;
        public ulong hits;
        public ulong purges;
        public uint purgeable_count;
        public uint speculative_count;
        public ulong decompressions;
        public ulong compressions;
        public ulong swapins;
        public ulong swapouts;
        public uint compressor_page_count;
        public uint throttled_count;
        public uint external_page_count;
        public uint internal_page_count;
        public ulong total_uncompressed_pages_in_compressor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct rusage_info_v2
    {
        public fixed byte ri_uuid[16];
        public ulong ri_user_time;
        public ulong ri_system_time;
        public ulong ri_pkg_idle_wkups;
        public ulong ri_interrupt_wkups;
        public ulong ri_pageins;
        public ulong ri_wired_size;
        public ulong ri_resident_size;
        public ulong ri_phys_footprint;
        public ulong ri_proc_start_abstime;
        public ulong ri_proc_exit_abstime;
        public ulong ri_child_user_time;
        public ulong ri_child_system_time;
        public ulong ri_child_pkg_idle_wkups;
        public ulong ri_child_interrupt_wkups;
        public ulong ri_child_pageins;
        public ulong ri_child_elapsed_abstime;
        public ulong ri_diskio_bytesread;
        public ulong ri_diskio_byteswritten;
    }

    [DllImport("libSystem.dylib")]
    public static extern uint geteuid();

    [DllImport("libSystem.dylib", SetLastError = true)]
    public static extern int setpriority(int which, uint who, int prio);

    [DllImport("libSystem.dylib", SetLastError = true)]
    public static extern int getpriority(int which, uint who);

    [DllImport("libSystem.dylib", SetLastError = true)]
    public static extern int proc_listallpids(nint buffer, int buffersize);

    [DllImport("libSystem.dylib", SetLastError = true)]
    public static extern int proc_pidpath(int pid, [Out] byte[] buffer, uint buffersize);

    [DllImport("libSystem.dylib", SetLastError = true)]
    public static extern int proc_pid_rusage(int pid, int flavor, out rusage_info_v2 buffer);

    [DllImport("libSystem.dylib", CharSet = CharSet.Ansi, SetLastError = true)]
    public static extern int sysctlbyname(string name, out long oldp, ref nuint oldlenp, nint newp, nuint newlen);

    [DllImport("libSystem.dylib", CharSet = CharSet.Ansi, SetLastError = true)]
    public static extern int sysctlbyname(string name, out MacTimeVal oldp, ref nuint oldlenp, nint newp, nuint newlen);

    [DllImport("libSystem.dylib")]
    public static extern uint mach_host_self();

    [DllImport("libSystem.dylib")]
    public static extern ulong mach_absolute_time();

    [DllImport("libSystem.dylib")]
    public static extern int host_page_size(uint host, out nuint pageSize);

    [DllImport("libSystem.dylib")]
    public static extern int host_statistics64(uint host, int flavor, out vm_statistics64 hostInfoOut, ref uint hostInfoOutCnt);

    [DllImport("libSystem.dylib")]
    public static extern int host_processor_info(uint host, int flavor, out uint outProcessorCount, out nint outProcessorInfo, out uint outProcessorInfoCnt);

    [DllImport("libSystem.dylib")]
    public static extern uint mach_task_self();

    [DllImport("libSystem.dylib")]
    public static extern int vm_deallocate(uint targetTask, nint address, nuint size);
}

[SupportedOSPlatform("macos")]
internal sealed class MacProcessProvider : IProcessProvider
{
    public bool IsElevated => MacNative.geteuid() == 0;
    public string CurrentUserName => Environment.UserName;

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers)
    {
        var list = new List<ProcessRawSample>(256);
        string currentUser = CurrentUserName;

        // Enrich username/ppid/command map via fast single `ps` snapshot, and merge with `proc_pid_rusage` for exact I/O + footprint
        var psMap = ReadPsTable();

        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    int pid = proc.Id;
                    if (pid <= 0) continue;

                    psMap.TryGetValue(pid, out var meta);
                    string user = !string.IsNullOrEmpty(meta.User) ? meta.User : currentUser;

                    if (!includeAllUsers && !string.Equals(user, currentUser, StringComparison.Ordinal))
                        continue;

                    string path = GetPidPath(pid);
                    string name = !string.IsNullOrEmpty(path) ? Path.GetFileName(path) : proc.ProcessName;

                    long ws = SafeGet(() => proc.WorkingSet64);
                    long peakWs = SafeGet(() => proc.PeakWorkingSet64);
                    long privWs = ws;
                    long ioReadBytes = 0, ioWriteBytes = 0, pageFaults = 0, wired = 0;
                    TimeSpan cpuTime = SafeGet(() => proc.TotalProcessorTime);
                    long processStart = 0;

                    if (MacNative.proc_pid_rusage(pid, MacNative.RUSAGE_INFO_V2, out var ru) == 0)
                    {
                        if (ru.ri_resident_size > 0) ws = (long)ru.ri_resident_size;
                        if (ru.ri_phys_footprint > 0) privWs = (long)ru.ri_phys_footprint;
                        wired = (long)ru.ri_wired_size;
                        pageFaults = (long)ru.ri_pageins;
                        ioReadBytes = (long)ru.ri_diskio_bytesread;
                        ioWriteBytes = (long)ru.ri_diskio_byteswritten;
                        processStart = (long)ru.ri_proc_start_abstime;
                    }

                    int nice = MacNative.getpriority(MacNative.PRIO_PROCESS, (uint)pid);

                    list.Add(new ProcessRawSample
                    {
                        Pid = pid,
                        ProcessStart = processStart > 0 ? processStart : -SafeGet(() => proc.StartTime.ToUniversalTime().Ticks),
                        ParentPid = meta.Ppid,
                        ImageName = name,
                        Is32BitOn64BitOs = false,
                        IsSystemIdle = false,
                        IsCriticalSystemProcess = pid == 1 || name is "kernel_task" or "launchd" or "WindowServer",
                        UserName = user,
                        SessionId = user == "root" ? 0 : 1,
                        TotalCpuTime = cpuTime,
                        BasePriority = MapNice(nice),
                        WorkingSetBytes = ws,
                        PeakWorkingSetBytes = Math.Max(peakWs, ws),
                        PrivateWorkingSetBytes = privWs,
                        CommitSizeBytes = privWs,
                        PagedPoolBytes = 0,
                        NonPagedPoolBytes = wired,
                        PageFaults = pageFaults,
                        Handles = 0,
                        Threads = SafeGet(() => proc.Threads.Count, 1),
                        UserObjects = null,
                        GdiObjects = null,
                        IoReads = 0,
                        IoWrites = 0,
                        IoOther = 0,
                        IoReadBytes = ioReadBytes,
                        IoWriteBytes = ioWriteBytes,
                        IoOtherBytes = 0,
                        ImagePathName = path,
                        CommandLine = string.IsNullOrEmpty(meta.Args) ? path : meta.Args,
                        UacVirtualization = UacVirtualizationState.NotApplicable,
                        Description = name,
                        Dep = DepState.Enabled
                    });
                }
                catch { }
            }
        }

        return list;
    }

    public OperationResult TerminateProcess(int pid, bool killTree)
    {
        if (pid <= 1 || pid == Environment.ProcessId)
            return new OperationResult(false, Localizer.Instance["Dlg_CriticalBlock_Title"], IsCriticalProcess: true);

        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill(killTree);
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
        int rc = MacNative.setpriority(MacNative.PRIO_PROCESS, (uint)pid, nice);
        return rc == 0
            ? new OperationResult(true, "OK")
            : new OperationResult(false, $"errno {Marshal.GetLastPInvokeError()}", RequiresElevation: nice < 0 && !IsElevated);
    }

    public ProcessorAffinityInfo? GetAffinity(int pid)
    {
        int cpus = Math.Clamp(Environment.ProcessorCount, 1, 64);
        ulong full = cpus == 64 ? ulong.MaxValue : ((1UL << cpus) - 1UL);
        return new ProcessorAffinityInfo(1, 0, cpus, full);
    }

    public OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask)
        => new(false, "macOS XNU scheduler manages core affinity automatically via QoS classes.");

    public OperationResult SetUacVirtualization(int pid, bool enabled)
        => new(false, Localizer.Instance["Val_NA"]);

    public OperationResult CreateDumpFile(int pid, string processName)
    {
        string safe = string.Concat(processName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        string outPath = Path.Combine(Path.GetTempPath(), $"{safe}_{pid}.DMP");
        var (_, err, code) = MacCmd.Run("sample", $"{pid} 1 -file \"{outPath}\"", 6000);
        return code == 0 && File.Exists(outPath)
            ? new OperationResult(true, outPath)
            : new OperationResult(false, err);
    }

    public OperationResult OpenFileLocation(string imagePath)
    {
        if (string.IsNullOrEmpty(imagePath)) return new OperationResult(false, "Path unavailable.");
        MacCmd.Run("open", $"-R \"{imagePath}\"", 2000);
        return new OperationResult(true, imagePath);
    }

    public OperationResult OpenFileProperties(string imagePath)
        => OpenFileLocation(imagePath);

    public OperationResult RestartElevated(string[] args)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return new OperationResult(false, "Executable unavailable.");
        MacCmd.Run("osascript", $"-e 'do shell script \"\\\"{exe}\\\" --all-users &\" with administrator privileges'", 15000);
        return new OperationResult(true, "Elevated");
    }

    private static string GetPidPath(int pid)
    {
        var buf = new byte[4096];
        int len = MacNative.proc_pidpath(pid, buf, (uint)buf.Length);
        return len > 0 ? System.Text.Encoding.UTF8.GetString(buf, 0, len) : string.Empty;
    }

    private static Dictionary<int, (int Ppid, string User, string Args)> ReadPsTable()
    {
        var dict = new Dictionary<int, (int, string, string)>();
        var (stdout, _, code) = MacCmd.Run("/bin/ps", "-axo pid=,ppid=,user=,command=", 1200);
        if (code != 0 || string.IsNullOrEmpty(stdout)) return dict;

        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && int.TryParse(parts[0], out int pid) && int.TryParse(parts[1], out int ppid))
            {
                dict[pid] = (ppid, parts[2], parts.Length == 4 ? parts[3] : string.Empty);
            }
        }
        return dict;
    }

    private static T SafeGet<T>(Func<T> fn, T fallback = default!)
    {
        try { return fn(); }
        catch { return fallback; }
    }

    private static ProcessPriorityLevel MapNice(int nice) => nice switch
    {
        <= -15 => ProcessPriorityLevel.Realtime,
        <= -8 => ProcessPriorityLevel.High,
        <= -1 => ProcessPriorityLevel.AboveNormal,
        0 => ProcessPriorityLevel.Normal,
        <= 10 => ProcessPriorityLevel.BelowNormal,
        _ => ProcessPriorityLevel.Low
    };
}

[SupportedOSPlatform("macos")]
internal sealed class MacPerformanceProvider : IPerformanceProvider
{
    public SystemPerformanceRawSample GetSystemPerformance()
    {
        var cores = ReadCpuCores();

        uint host = MacNative.mach_host_self();
        MacNative.host_page_size(host, out nuint pageSizeVal);
        long pageSize = pageSizeVal > 0 ? (long)pageSizeVal : 4096;

        nuint memLen = sizeof(long);
        MacNative.sysctlbyname("hw.memsize", out long totalBytes, ref memLen, nint.Zero, 0);
        long totalMb = totalBytes / (1024 * 1024);

        uint vmCnt = (uint)(Marshal.SizeOf<MacNative.vm_statistics64>() / sizeof(int));
        long freeMb = 0, standbyMb = 0, modifiedMb = 0, wiredMb = 0, compressedMb = 0;

        if (MacNative.host_statistics64(host, MacNative.HOST_VM_INFO64, out var vm, ref vmCnt) == 0)
        {
            freeMb = (long)vm.free_count * pageSize / (1024 * 1024);
            standbyMb = ((long)vm.inactive_count + vm.external_page_count + vm.purgeable_count) * pageSize / (1024 * 1024);
            wiredMb = (long)vm.wire_count * pageSize / (1024 * 1024);
            compressedMb = (long)vm.compressor_page_count * pageSize / (1024 * 1024);
        }

        long cachedMb = standbyMb + modifiedMb;
        long availMb = Math.Min(totalMb, standbyMb + freeMb);
        long inUseMb = Math.Max(0, totalMb - availMb);

        nuint btLen = (nuint)Marshal.SizeOf<MacNative.MacTimeVal>();
        TimeSpan uptime = TimeSpan.Zero;
        if (MacNative.sysctlbyname("kern.boottime", out MacNative.MacTimeVal bt, ref btLen, nint.Zero, 0) == 0 && bt.tv_sec > 0)
        {
            long nowEpoch = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            uptime = TimeSpan.FromSeconds(Math.Max(0, nowEpoch - bt.tv_sec));
        }

        int procCount = MacNative.proc_listallpids(nint.Zero, 0);

        return new SystemPerformanceRawSample
        {
            Cores = cores,
            InstalledPhysicalMb = totalMb,
            TotalPhysicalMb = totalMb,
            CachedMb = cachedMb,
            AvailableMb = availMb,
            FreeMb = freeMb,
            InUseMb = inUseMb,
            ModifiedMb = modifiedMb,
            StandbyMb = standbyMb,
            HardwareReservedMb = 0,
            KernelPagedMb = compressedMb,
            KernelNonPagedMb = wiredMb,
            TotalHandles = 0,
            TotalThreads = procCount * 3,
            TotalProcesses = Math.Max(1, procCount),
            UpTime = uptime,
            CommitCurrentMb = inUseMb,
            CommitLimitMb = totalMb
        };
    }

    private static List<LogicalCoreRawTimes> ReadCpuCores()
    {
        var list = new List<LogicalCoreRawTimes>();
        uint host = MacNative.mach_host_self();
        if (MacNative.host_processor_info(host, MacNative.PROCESSOR_CPU_LOAD_INFO, out uint cpuCount, out nint infoPtr, out uint infoCnt) == 0 && infoPtr != nint.Zero)
        {
            try
            {
                // CPU_STATE_USER=0, CPU_STATE_SYSTEM=1, CPU_STATE_IDLE=2, CPU_STATE_NICE=3
                for (int i = 0; i < cpuCount; i++)
                {
                    uint user = (uint)Marshal.ReadInt32(infoPtr, (i * 4 + 0) * 4);
                    uint sys = (uint)Marshal.ReadInt32(infoPtr, (i * 4 + 1) * 4);
                    uint idle = (uint)Marshal.ReadInt32(infoPtr, (i * 4 + 2) * 4);
                    uint nice = (uint)Marshal.ReadInt32(infoPtr, (i * 4 + 3) * 4);
                    list.Add(new LogicalCoreRawTimes(i / 64, i % 64, idle, sys, user + nice));
                }
            }
            finally
            {
                MacNative.vm_deallocate(MacNative.mach_task_self(), infoPtr, infoCnt * sizeof(int));
            }
        }

        if (list.Count == 0)
            list.Add(new LogicalCoreRawTimes(0, 0, 100, 0, 0));

        return list;
    }
}

[SupportedOSPlatform("macos")]
internal sealed class MacWindowProvider : IWindowProvider
{
    public bool ShowEmptyApplicationsTab => false;

    public IReadOnlyList<AppWindowInfo> GetApplicationWindows()
    {
        var list = new List<AppWindowInfo>();
        var (stdout, _, code) = MacCmd.Run("osascript", "-e 'tell application \"System Events\" to get {unix id, name} of every process whose background only is false'", 1200);
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            var halves = stdout.Trim().Split(", ");
            int half = halves.Length / 2;
            for (int i = 0; i < half; i++)
            {
                if (int.TryParse(halves[i].Trim(), out int pid) && pid != Environment.ProcessId)
                {
                    string name = halves[half + i].Trim();
                    list.Add(new AppWindowInfo(pid, name, AppWindowStatus.Running, pid, name));
                }
            }
        }
        return list;
    }

    public OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung)
    {
        if (ownerPid <= 1) return new OperationResult(false, "Invalid PID.");
        try
        {
            using var p = Process.GetProcessById(ownerPid);
            if (!forceIfHung)
            {
                MacCmd.Run("osascript", $"-e 'tell application \"System Events\" to tell (first process whose unix id is {ownerPid}) to quit'", 2000);
                return new OperationResult(true, "OK");
            }
            p.Kill();
            return new OperationResult(true, "OK");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult SwitchToWindow(nint windowHandle)
    {
        int pid = (int)windowHandle;
        MacCmd.Run("osascript", $"-e 'tell application \"System Events\" to set frontmost of (first process whose unix id is {pid}) to true'", 1500);
        return new OperationResult(true, "OK");
    }

    public OperationResult BringToFront(nint windowHandle) => SwitchToWindow(windowHandle);

    public OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode)
    {
        if (windowHandles.Count > 0) SwitchToWindow(windowHandles[0]);
        return new OperationResult(true, "OK");
    }

    public OperationResult StartNewTask(string command, bool runAsAdmin)
    {
        if (string.IsNullOrWhiteSpace(command)) return new OperationResult(false, "Empty command.");
        var (_, err, code) = runAsAdmin
            ? MacCmd.Run("osascript", $"-e 'do shell script \"{command.Replace("\"", "\\\"")}\" with administrator privileges'", 10000)
            : MacCmd.Run("/bin/sh", $"-c \"{command.Replace("\"", "\\\"")}\"", 2000);
        return code == 0 ? new OperationResult(true, command) : new OperationResult(false, err);
    }

    public OperationResult OpenSystemTerminal()
    {
        MacCmd.Run("open", "-a Terminal", 2000);
        return new OperationResult(true, "Terminal.app");
    }
}

[SupportedOSPlatform("macos")]
internal sealed class MacServiceProvider : IServiceProviderBackend
{
    public IReadOnlyList<ServiceInfo> GetServices()
    {
        var list = new List<ServiceInfo>();
        var (stdout, _, code) = MacCmd.Run("launchctl", "list", 1500);
        if (code == 0 && !string.IsNullOrEmpty(stdout))
        {
            foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                int? pid = int.TryParse(parts[0], out int parsedPid) && parsedPid > 0 ? parsedPid : null;
                string label = parts[2].Trim();
                var status = pid.HasValue ? ServiceRunStatus.Running : ServiceRunStatus.Stopped;
                string group = label.StartsWith("com.apple.", StringComparison.Ordinal) ? "com.apple" : "user/daemon";
                list.Add(new ServiceInfo(label, pid, label, status, group));
            }
        }
        return list;
    }

    public OperationResult StartService(string serviceName)
    {
        var (_, err, code) = MacCmd.Run("launchctl", $"start {serviceName}", 3000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, err, RequiresElevation: true);
    }

    public OperationResult StopService(string serviceName)
    {
        var (_, err, code) = MacCmd.Run("launchctl", $"stop {serviceName}", 3000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, err, RequiresElevation: true);
    }

    public OperationResult OpenNativeServicesManager()
    {
        MacCmd.Run("open", "-a \"Activity Monitor\"", 2000);
        return new OperationResult(true, "Activity Monitor");
    }
}

[SupportedOSPlatform("macos")]
internal sealed class MacUserSessionProvider : IUserSessionProvider
{
    public IReadOnlyList<UserSessionInfo> GetUserSessions()
    {
        var list = new List<UserSessionInfo>();
        var (stdout, _, code) = MacCmd.Run("who", "", 1000);
        if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            int idx = 1;
            foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                list.Add(new UserSessionInfo(
                    parts[0],
                    idx++,
                    Localizer.Instance.Language == AppLanguage.Russian ? "Активен" : "Active",
                    string.Empty,
                    parts[1],
                    string.Equals(parts[0], Environment.UserName, StringComparison.Ordinal)));
            }
        }

        if (list.Count == 0)
            list.Add(new UserSessionInfo(Environment.UserName, 1, "Active", string.Empty, "console", true));

        return list;
    }

    public OperationResult DisconnectSession(int sessionId) => new(false, Localizer.Instance["Val_NA"]);
    public OperationResult LogoffSession(int sessionId) => new(false, "Requires launchctl bootout confirmation.");

    public OperationResult SendMessage(int sessionId, string title, string message)
    {
        var (_, err, code) = MacCmd.Run("osascript", $"-e 'display alert \"{title}\" message \"{message}\"'", 3000);
        return code == 0 ? new OperationResult(true, "OK") : new OperationResult(false, err);
    }

    public OperationResult ConnectSession(int sessionId) => new(false, Localizer.Instance["Val_NA"]);
    public OperationResult RemoteControlSession(int sessionId) => new(false, Localizer.Instance["Val_NA"]);
}

internal static class MacCmd
{
    public static (string StdOut, string StdErr, int ExitCode) Run(string file, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return (string.Empty, "Failed to start", -1);
            string o = p.StandardOutput.ReadToEnd();
            string e = p.StandardError.ReadToEnd();
            p.WaitForExit(timeoutMs);
            return (o, e, p.HasExited ? p.ExitCode : -1);
        }
        catch (Exception ex)
        {
            return (string.Empty, ex.Message, -1);
        }
    }
}
