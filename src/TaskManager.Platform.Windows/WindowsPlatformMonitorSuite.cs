using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;
using static TaskManager.Platform.Windows.Win32Native;

namespace TaskManager.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsPlatformMonitorSuite : IPlatformMonitorSuite
{
    public string PlatformName => "Windows (Win32 / NT Native)";
    public IProcessProvider Processes { get; } = new Win32ProcessProvider();
    public IPerformanceProvider Performance { get; } = new Win32PerformanceProvider();
    public IWindowProvider Windows { get; } = new Win32WindowProvider();
    public IServiceProviderBackend Services { get; } = new Win32ServiceProvider();
    public INetworkProvider Network { get; } = new CrossPlatformNetworkProvider();
    public IProcessAcceleratorProvider Accelerators { get; } = new WindowsAcceleratorProvider();
    public IProcessNetworkProvider ProcessNetwork { get; } = new WindowsProcessNetworkProvider();
    public IUserSessionProvider Users { get; } = new Win32UserSessionProvider();
}

[SupportedOSPlatform("windows")]
internal sealed class Win32ProcessProvider : IProcessProvider
{
    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Registry", "smss.exe", "csrss.exe",
        "wininit.exe", "services.exe", "lsass.exe", "winlogon.exe", "Memory Compression"
    };

    private readonly ConcurrentDictionary<string, string> _descriptionCache = new(StringComparer.OrdinalIgnoreCase);

    public bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public string CurrentUserName => Environment.UserName;

    public IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers)
    {
        var list = new List<ProcessRawSample>(256);
        var currentUser = CurrentUserName;
        uint currentSessionId = 0;
        ProcessIdToSessionId((uint)Environment.ProcessId, out currentSessionId);

        // Read NT kernel SystemProcessInformation (class 5) in one fast call so even protected
        // Session 0 SYSTEM / svchost.exe processes report real PrivateWorkingSet, WorkingSet, CPU, Handles, and I/O!
        var ntSysMap = QueryNtSystemProcessMap();

        nint snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE || snap == nint.Zero)
            return list;

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry))
                return list;

            do
            {
                int pid = (int)entry.th32ProcessID;
                string exeName = string.IsNullOrWhiteSpace(entry.szExeFile)
                    ? (pid == 0 ? "System Idle Process" : "System")
                    : entry.szExeFile;

                if (pid == 0)
                {
                    if (includeAllUsers)
                    {
                        list.Add(new ProcessRawSample
                        {
                            Pid = 0,
                            ParentPid = 0,
                            ImageName = "System Idle Process",
                            IsSystemIdle = true,
                            IsCriticalSystemProcess = true,
                            UserName = "SYSTEM",
                            SessionId = 0,
                            Threads = Environment.ProcessorCount,
                            BasePriority = ProcessPriorityLevel.Low,
                            Description = Localizer.Instance.Language == AppLanguage.Russian
                                ? "Процент времени бездействия процессора"
                                : "Percentage of time the processor is idle"
                        });
                    }
                    continue;
                }

                uint sessionId = 0;
                ProcessIdToSessionId((uint)pid, out sessionId);

                ntSysMap.TryGetValue(pid, out var ntInfo);
                if (sessionId == 0 && ntInfo.SessionId > 0)
                    sessionId = ntInfo.SessionId;

                nint hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
                if (hProc == nint.Zero)
                    hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);

                string userName = string.Empty;
                string fullPath = string.Empty;
                string cmdLine = string.Empty;
                bool isWow64 = false;
                TimeSpan cpuTime = ntInfo.TotalCpuTime;
                long processStart = ntInfo.ProcessStart;
                long ws = ntInfo.WorkingSetBytes;
                long peakWs = ntInfo.PeakWorkingSetBytes;
                long privWs = ntInfo.PrivateWorkingSetBytes;
                long commit = ntInfo.CommitBytes;
                long paged = ntInfo.PagedPoolBytes;
                long nonPaged = ntInfo.NonPagedPoolBytes;
                long pageFaults = ntInfo.PageFaults;
                int handles = ntInfo.Handles;
                int? gdiObj = null, userObj = null;
                long ioR = ntInfo.IoReads, ioW = ntInfo.IoWrites, ioO = ntInfo.IoOther;
                long ioRB = ntInfo.IoReadBytes, ioWB = ntInfo.IoWriteBytes, ioOB = ntInfo.IoOtherBytes;
                var uacState = UacVirtualizationState.NotApplicable;
                var depState = DepState.NotApplicable;
                var prioLevel = MapBasePriority(entry.pcPriClassBase);

                if (hProc != nint.Zero)
                {
                    try
                    {
                        fullPath = QueryImagePath(hProc);
                        if (Environment.Is64BitOperatingSystem && IsWow64Process(hProc, out bool wow) && wow)
                            isWow64 = true;

                        if (GetProcessTimes(hProc, out var creationTime, out _, out var kt, out var ut))
                        {
                            processStart = (long)creationTime.ToUInt64();
                            ulong ticks100ns = kt.ToUInt64() + ut.ToUInt64();
                            cpuTime = TimeSpan.FromTicks((long)ticks100ns);
                        }

                        var mem = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
                        if (GetProcessMemoryInfo(hProc, out mem, mem.cb))
                        {
                            ws = (long)mem.WorkingSetSize;
                            peakWs = (long)mem.PeakWorkingSetSize;
                            privWs = mem.PrivateWorkingSetSize > 0 ? (long)mem.PrivateWorkingSetSize : (long)mem.PrivateUsage;
                            commit = (long)mem.PrivateUsage;
                            paged = (long)mem.QuotaPagedPoolUsage;
                            nonPaged = (long)mem.QuotaNonPagedPoolUsage;
                            pageFaults = mem.PageFaultCount;
                        }

                        if (GetProcessHandleCount(hProc, out uint hc))
                            handles = (int)hc;

                        gdiObj = (int)GetGuiResources(hProc, GR_GDIOBJECTS);
                        userObj = (int)GetGuiResources(hProc, GR_USEROBJECTS);

                        if (GetProcessIoCounters(hProc, out var io))
                        {
                            ioR = (long)io.ReadOperationCount;
                            ioW = (long)io.WriteOperationCount;
                            ioO = (long)io.OtherOperationCount;
                            ioRB = (long)io.ReadTransferCount;
                            ioWB = (long)io.WriteTransferCount;
                            ioOB = (long)io.OtherTransferCount;
                        }

                        uint pc = GetPriorityClass(hProc);
                        if (pc != 0)
                            prioLevel = MapPriorityClass(pc);

                        ReadTokenUserAndUac(hProc, out userName, out uacState);
                        cmdLine = QueryProcessCommandLine(hProc);

                        if (Environment.Is64BitOperatingSystem && !isWow64)
                        {
                            depState = DepState.Enabled; // Always enabled for 64-bit processes on Windows
                        }
                        else if (GetProcessDEPPolicy(hProc, out uint depFlags, out _))
                        {
                            depState = (depFlags & 0x1) != 0 ? DepState.Enabled : DepState.Disabled;
                        }
                    }
                    finally
                    {
                        CloseHandle(hProc);
                    }
                }

                if (string.IsNullOrEmpty(userName))
                {
                    userName = sessionId == 0 ? "SYSTEM" : (sessionId == currentSessionId ? currentUser : $"Session {sessionId}");
                }

                if (!includeAllUsers &&
                    !string.Equals(userName, currentUser, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string description = GetFileDescription(fullPath, exeName);

                list.Add(new ProcessRawSample
                {
                    Pid = pid,
                    ParentPid = (int)entry.th32ParentProcessID,
                    ProcessStart = processStart,
                    ImageName = exeName,
                    Is32BitOn64BitOs = isWow64,
                    IsSystemIdle = false,
                    IsCriticalSystemProcess = CriticalProcessNames.Contains(exeName) || pid <= 4,
                    UserName = userName,
                    SessionId = (int)sessionId,
                    TotalCpuTime = cpuTime,
                    BasePriority = prioLevel,
                    WorkingSetBytes = ws,
                    PeakWorkingSetBytes = peakWs,
                    PrivateWorkingSetBytes = privWs,
                    CommitSizeBytes = commit,
                    PagedPoolBytes = paged,
                    NonPagedPoolBytes = nonPaged,
                    PageFaults = pageFaults,
                    Handles = handles,
                    Threads = (int)entry.cntThreads,
                    UserObjects = userObj,
                    GdiObjects = gdiObj,
                    IoReads = ioR,
                    IoWrites = ioW,
                    IoOther = ioO,
                    IoReadBytes = ioRB,
                    IoWriteBytes = ioWB,
                    IoOtherBytes = ioOB,
                    ImagePathName = fullPath,
                    CommandLine = string.IsNullOrEmpty(cmdLine) ? fullPath : cmdLine,
                    UacVirtualization = uacState,
                    Description = description,
                    Dep = depState
                });
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return list;
    }

    public OperationResult TerminateProcess(int pid, bool killTree)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return new OperationResult(false, Localizer.Instance["Dlg_CriticalBlock_Title"], IsCriticalProcess: true);

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (CriticalProcessNames.Contains(proc.ProcessName) || CriticalProcessNames.Contains(proc.ProcessName + ".exe"))
                return new OperationResult(false, string.Format(Localizer.Instance["Dlg_CriticalBlock_Body"], proc.ProcessName), IsCriticalProcess: true);

            proc.Kill(killTree);
            return new OperationResult(true, "OK");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return new OperationResult(false, ex.Message, RequiresElevation: true);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult SetPriority(int pid, ProcessPriorityLevel priority)
    {
        uint cls = priority switch
        {
            ProcessPriorityLevel.Realtime => REALTIME_PRIORITY_CLASS,
            ProcessPriorityLevel.High => HIGH_PRIORITY_CLASS,
            ProcessPriorityLevel.AboveNormal => ABOVE_NORMAL_PRIORITY_CLASS,
            ProcessPriorityLevel.Normal => NORMAL_PRIORITY_CLASS,
            ProcessPriorityLevel.BelowNormal => BELOW_NORMAL_PRIORITY_CLASS,
            ProcessPriorityLevel.Low => IDLE_PRIORITY_CLASS,
            _ => NORMAL_PRIORITY_CLASS
        };

        nint hProc = OpenProcess(PROCESS_SET_INFORMATION, false, pid);
        if (hProc == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            if (!SetPriorityClass(hProc, cls))
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return new OperationResult(true, "OK");
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public ProcessorAffinityInfo? GetAffinity(int pid)
    {
        int groupCount = Math.Max(1, (int)GetActiveProcessorGroupCount());
        int currentGroup = 0;

        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == nint.Zero)
            return null;

        try
        {
            ushort count = 8;
            var groups = new ushort[count];
            if (GetProcessGroupAffinity(hProc, ref count, groups) && count > 0)
                currentGroup = groups[0];

            int cpusInGroup = Math.Clamp((int)GetActiveProcessorCount((ushort)currentGroup), 1, 64);
            if (GetProcessAffinityMask(hProc, out nuint procMask, out _))
                return new ProcessorAffinityInfo(groupCount, currentGroup, cpusInGroup, procMask);

            ulong fullMask = cpusInGroup == 64 ? ulong.MaxValue : ((1UL << cpusInGroup) - 1UL);
            return new ProcessorAffinityInfo(groupCount, currentGroup, cpusInGroup, fullMask);
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask)
    {
        if (affinityMask == 0)
            return new OperationResult(false, "Affinity mask cannot be zero.");

        nint hProc = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            if (!SetProcessAffinityMask(hProc, (nuint)affinityMask))
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return new OperationResult(true, "OK");
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public OperationResult SetUacVirtualization(int pid, bool enabled)
    {
        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            if (!OpenProcessToken(hProc, TOKEN_ADJUST_DEFAULT | TOKEN_QUERY, out nint hToken))
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

            try
            {
                uint val = enabled ? 1u : 0u;
                if (!SetTokenInformation(hToken, 24, ref val, sizeof(uint)))
                    return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return new OperationResult(true, "OK");
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public OperationResult CreateDumpFile(int pid, string processName)
    {
        string safeName = string.Concat(processName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = $"pid_{pid}";
        string dumpPath = Path.Combine(Path.GetTempPath(), $"{safeName}.DMP");
        int counter = 1;
        while (File.Exists(dumpPath))
            dumpPath = Path.Combine(Path.GetTempPath(), $"{safeName} ({counter++}).DMP");

        nint hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
        if (hProc == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            using var fs = new FileStream(dumpPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            // Try MiniDumpWithFullMemory (0x2), fallback to MiniDumpNormal (0x0)
            bool ok = MiniDumpWriteDump(hProc, (uint)pid, fs.SafeFileHandle, 0x00000002, nint.Zero, nint.Zero, nint.Zero);
            if (!ok)
            {
                fs.SetLength(0);
                ok = MiniDumpWriteDump(hProc, (uint)pid, fs.SafeFileHandle, 0x00000000, nint.Zero, nint.Zero, nint.Zero);
            }

            if (!ok)
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);

            return new OperationResult(true, dumpPath);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public OperationResult OpenFileLocation(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new OperationResult(false, "File path unavailable.");

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{imagePath}\"") { UseShellExecute = true });
            return new OperationResult(true, imagePath);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult OpenFileProperties(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return new OperationResult(false, "File path unavailable.");

        try
        {
            SHObjectProperties(nint.Zero, 0x00000002, imagePath, null);
            return new OperationResult(true, imagePath);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult RestartElevated(string[] args)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return new OperationResult(false, "Executable path unavailable.");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = string.Join(' ', args.Append("--all-users")),
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return new OperationResult(true, "Restarting elevated...");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    private static string QueryImagePath(nint hProc)
    {
        var buf = new char[1024];
        uint size = (uint)buf.Length;
        return QueryFullProcessImageNameW(hProc, 0, buf, ref size) && size > 0
            ? new string(buf, 0, (int)size)
            : string.Empty;
    }

    private static void ReadTokenUserAndUac(nint hProc, out string userName, out UacVirtualizationState uac)
    {
        userName = string.Empty;
        uac = UacVirtualizationState.NotApplicable;

        if (!OpenProcessToken(hProc, TOKEN_QUERY, out nint hToken))
            return;

        try
        {
            // TokenUser = 1
            GetTokenInformation(hToken, 1, nint.Zero, 0, out uint needed);
            if (needed > 0 && needed < 4096)
            {
                nint ptr = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (GetTokenInformation(hToken, 1, ptr, needed, out _))
                    {
                        var sidAttr = Marshal.PtrToStructure<SID_AND_ATTRIBUTES>(ptr);
                        var nameBuf = new char[256];
                        var domBuf = new char[256];
                        uint nameLen = (uint)nameBuf.Length;
                        uint domLen = (uint)domBuf.Length;
                        if (LookupAccountSidW(null, sidAttr.Sid, nameBuf, ref nameLen, domBuf, ref domLen, out _))
                            userName = new string(nameBuf, 0, (int)nameLen);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }

            // TokenVirtualizationAllowed = 23, TokenVirtualizationEnabled = 24
            nint flagPtr = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                if (GetTokenInformation(hToken, 23, flagPtr, sizeof(uint), out _))
                {
                    uint allowed = (uint)Marshal.ReadInt32(flagPtr);
                    if (allowed == 0)
                    {
                        uac = UacVirtualizationState.NotAllowed;
                    }
                    else if (GetTokenInformation(hToken, 24, flagPtr, sizeof(uint), out _))
                    {
                        uint enabled = (uint)Marshal.ReadInt32(flagPtr);
                        uac = enabled != 0 ? UacVirtualizationState.Enabled : UacVirtualizationState.Disabled;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(flagPtr);
            }
        }
        finally
        {
            CloseHandle(hToken);
        }
    }

    private static string QueryProcessCommandLine(nint hProc)
    {
        // ProcessCommandLineInformation = 60
        int status = NtQueryInformationProcess(hProc, 60, nint.Zero, 0, out uint needed);
        if (needed == 0 || needed > 262144)
            return string.Empty;

        nint buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            status = NtQueryInformationProcess(hProc, 60, buf, needed, out _);
            if (status == 0)
            {
                var us = Marshal.PtrToStructure<UNICODE_STRING>(buf);
                if (us.Buffer != nint.Zero && us.Length > 0)
                    return Marshal.PtrToStringUni(us.Buffer, us.Length / 2) ?? string.Empty;
            }
        }
        catch
        {
            // Ignore restricted system processes
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return string.Empty;
    }

    private string GetFileDescription(string fullPath, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return fallbackName;

        return _descriptionCache.GetOrAdd(fullPath, static path =>
        {
            try
            {
                if (!File.Exists(path)) return string.Empty;
                var info = FileVersionInfo.GetVersionInfo(path);
                return string.IsNullOrWhiteSpace(info.FileDescription)
                    ? Path.GetFileName(path)
                    : info.FileDescription;
            }
            catch
            {
                return string.Empty;
            }
        });
    }

    private readonly record struct NtProcData(
        uint SessionId,
        long ProcessStart,
        TimeSpan TotalCpuTime,
        long WorkingSetBytes,
        long PeakWorkingSetBytes,
        long PrivateWorkingSetBytes,
        long CommitBytes,
        long PagedPoolBytes,
        long NonPagedPoolBytes,
        long PageFaults,
        int Handles,
        long IoReads,
        long IoWrites,
        long IoOther,
        long IoReadBytes,
        long IoWriteBytes,
        long IoOtherBytes);

    private static Dictionary<int, NtProcData> QueryNtSystemProcessMap()
    {
        var map = new Dictionary<int, NtProcData>(256);
        if (nint.Size != 8) return map; // x64 layout offsets

        uint bufSize = 512 * 1024;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            nint buf = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                // SystemProcessInformation = 5
                int status = NtQuerySystemInformation(5, buf, bufSize, out uint needed);
                if (status == unchecked((int)0xC0000004)) // STATUS_INFO_LENGTH_MISMATCH
                {
                    bufSize = Math.Max(bufSize * 2, needed + 65536);
                    continue;
                }
                if (status != 0)
                    return map;

                int offset = 0;
                while (true)
                {
                    nint cur = buf + offset;
                    uint next = (uint)Marshal.ReadInt32(cur, 0);
                    int pid = (int)Marshal.ReadInt64(cur, 80);

                    if (pid > 0)
                    {
                        long privWs = Marshal.ReadInt64(cur, 8);
                        long userTicks = Marshal.ReadInt64(cur, 40);
                        long kernelTicks = Marshal.ReadInt64(cur, 48);
                        int handles = Marshal.ReadInt32(cur, 96);
                        uint sess = (uint)Marshal.ReadInt32(cur, 100);
                        uint pf = (uint)Marshal.ReadInt32(cur, 128);
                        long peakWs = Marshal.ReadInt64(cur, 136);
                        long ws = Marshal.ReadInt64(cur, 144);
                        long paged = Marshal.ReadInt64(cur, 160);
                        long nonPaged = Marshal.ReadInt64(cur, 176);
                        long commit = Marshal.ReadInt64(cur, 184);
                        long ioR = Marshal.ReadInt64(cur, 208);
                        long ioW = Marshal.ReadInt64(cur, 216);
                        long ioO = Marshal.ReadInt64(cur, 224);
                        long ioRB = Marshal.ReadInt64(cur, 232);
                        long ioWB = Marshal.ReadInt64(cur, 240);
                        long ioOB = Marshal.ReadInt64(cur, 248);

                        map[pid] = new NtProcData(
                            sess,
                            Marshal.ReadInt64(cur, 32),
                            TimeSpan.FromTicks(Math.Max(0, userTicks + kernelTicks)),
                            ws,
                            peakWs,
                            privWs > 0 ? privWs : commit,
                            commit,
                            paged,
                            nonPaged,
                            pf,
                            handles,
                            ioR, ioW, ioO, ioRB, ioWB, ioOB);
                    }

                    if (next == 0) break;
                    offset += (int)next;
                }
                return map;
            }
            catch
            {
                return map;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        return map;
    }

    private static ProcessPriorityLevel MapPriorityClass(uint cls) => cls switch
    {
        REALTIME_PRIORITY_CLASS => ProcessPriorityLevel.Realtime,
        HIGH_PRIORITY_CLASS => ProcessPriorityLevel.High,
        ABOVE_NORMAL_PRIORITY_CLASS => ProcessPriorityLevel.AboveNormal,
        BELOW_NORMAL_PRIORITY_CLASS => ProcessPriorityLevel.BelowNormal,
        IDLE_PRIORITY_CLASS => ProcessPriorityLevel.Low,
        _ => ProcessPriorityLevel.Normal
    };

    private static ProcessPriorityLevel MapBasePriority(int basePrio) => basePrio switch
    {
        >= 24 => ProcessPriorityLevel.Realtime,
        >= 13 => ProcessPriorityLevel.High,
        >= 10 => ProcessPriorityLevel.AboveNormal,
        >= 8 => ProcessPriorityLevel.Normal,
        >= 6 => ProcessPriorityLevel.BelowNormal,
        _ => ProcessPriorityLevel.Low
    };
}
