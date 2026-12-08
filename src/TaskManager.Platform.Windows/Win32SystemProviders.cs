using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using static TaskManager.Platform.Windows.Win32Native;

namespace TaskManager.Platform.Windows;

[SupportedOSPlatform("windows")]
internal sealed class Win32PerformanceProvider : IPerformanceProvider
{
    public SystemPerformanceRawSample GetSystemPerformance()
    {
        var cores = ReadLogicalCores();

        long pageSize = 4096;
        long totalMb = 0, availMb = 0, cachedMb = 0, freeMb = 0;
        long pagedMb = 0, nonPagedMb = 0;
        long commitCurMb = 0, commitLimMb = 0;
        long handles = 0;
        int threads = 0, procs = 0;

        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (GetPerformanceInfo(out perf, perf.cb))
        {
            pageSize = Math.Max(4096L, (long)perf.PageSize);
            totalMb = (long)perf.PhysicalTotal * pageSize / (1024 * 1024);
            availMb = (long)perf.PhysicalAvailable * pageSize / (1024 * 1024);
            cachedMb = (long)perf.SystemCache * pageSize / (1024 * 1024);
            pagedMb = (long)perf.KernelPaged * pageSize / (1024 * 1024);
            nonPagedMb = (long)perf.KernelNonpaged * pageSize / (1024 * 1024);
            commitCurMb = (long)perf.CommitTotal * pageSize / (1024 * 1024);
            commitLimMb = (long)perf.CommitLimit * pageSize / (1024 * 1024);
            handles = perf.HandleCount;
            threads = (int)perf.ThreadCount;
            procs = (int)perf.ProcessCount;
        }
        else
        {
            var memEx = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref memEx))
            {
                totalMb = (long)(memEx.ullTotalPhys / (1024 * 1024));
                availMb = (long)(memEx.ullAvailPhys / (1024 * 1024));
                commitLimMb = (long)(memEx.ullTotalPageFile / (1024 * 1024));
                commitCurMb = Math.Max(0, commitLimMb - (long)(memEx.ullAvailPageFile / (1024 * 1024)));
            }
        }

        long installedMb = totalMb;
        if (GetPhysicallyInstalledSystemMemory(out ulong installedKb) && installedKb > 0)
            installedMb = Math.Max(totalMb, (long)(installedKb / 1024));

        long hwReservedMb = Math.Max(0, installedMb - totalMb);

        // Query NT SystemMemoryListInformation (class 80) when permitted; otherwise derive consistent Win7 segments (PDF pp. 26-27)
        long standbyMb, modifiedMb;
        if (TryQueryMemoryListSegments(pageSize, out long ntFreeMb, out long ntStandbyMb, out long ntModifiedMb))
        {
            freeMb = ntFreeMb;
            standbyMb = ntStandbyMb;
            modifiedMb = ntModifiedMb;
            cachedMb = standbyMb + modifiedMb;
            availMb = standbyMb + freeMb;
        }
        else
        {
            // Canonical Windows 7 formulas (PDF p. 26):
            // Cached = Standby + Modified
            // Available = Standby + Free
            // Standby cannot exceed min(Cached, Available)
            standbyMb = Math.Max(0, Math.Min(cachedMb, (long)(availMb * 0.92)));
            freeMb = Math.Max(0, availMb - standbyMb);
            modifiedMb = Math.Max(0, cachedMb - standbyMb);
        }

        long inUseMb = Math.Max(0, totalMb - modifiedMb - standbyMb - freeMb);
        var uptime = TimeSpan.FromMilliseconds(GetTickCount64());

        return new SystemPerformanceRawSample
        {
            Cores = cores,
            InstalledPhysicalMb = installedMb,
            TotalPhysicalMb = totalMb,
            CachedMb = cachedMb,
            AvailableMb = availMb,
            FreeMb = freeMb,
            InUseMb = inUseMb,
            ModifiedMb = modifiedMb,
            StandbyMb = standbyMb,
            HardwareReservedMb = hwReservedMb,
            KernelPagedMb = pagedMb,
            KernelNonPagedMb = nonPagedMb,
            TotalHandles = handles,
            TotalThreads = threads,
            TotalProcesses = procs,
            UpTime = uptime,
            CommitCurrentMb = commitCurMb,
            CommitLimitMb = commitLimMb
        };
    }

    private static List<LogicalCoreRawTimes> ReadLogicalCores()
    {
        int count = Math.Max(1, Environment.ProcessorCount);
        int structSize = Marshal.SizeOf<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
        uint bufLen = (uint)(structSize * count);
        nint buf = Marshal.AllocHGlobal((int)bufLen);
        var cores = new List<LogicalCoreRawTimes>(count);

        try
        {
            // SystemProcessorPerformanceInformation = 8
            int status = NtQuerySystemInformation(8, buf, bufLen, out uint retLen);
            int returnedCount = status == 0 ? Math.Max(1, (int)(retLen / structSize)) : 0;

            for (int i = 0; i < returnedCount; i++)
            {
                var info = Marshal.PtrToStructure<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>(buf + i * structSize);
                // Note: NT KernelTime includes IdleTime! Actual Kernel busy = KernelTime - IdleTime
                ulong idle = (ulong)Math.Max(0, info.IdleTime);
                ulong kernelTotal = (ulong)Math.Max(0, info.KernelTime);
                ulong kernelBusy = kernelTotal > idle ? kernelTotal - idle : 0;
                ulong userBusy = (ulong)Math.Max(0, info.UserTime);

                cores.Add(new LogicalCoreRawTimes(i / 64, i % 64, idle, kernelBusy, userBusy));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        if (cores.Count == 0)
        {
            ulong tick = GetTickCount64();
            for (int i = 0; i < count; i++)
                cores.Add(new LogicalCoreRawTimes(i / 64, i % 64, tick, 0, 0));
        }

        return cores;
    }

    private static bool TryQueryMemoryListSegments(long pageSize, out long freeMb, out long standbyMb, out long modifiedMb)
    {
        freeMb = standbyMb = modifiedMb = 0;
        // SYSTEM_MEMORY_LIST_INFORMATION on x64 is 176 bytes (22 * 8-byte nuint fields)
        const int size = 256;
        nint buf = Marshal.AllocHGlobal(size);
        try
        {
            int status = NtQuerySystemInformation(80, buf, size, out uint retLen);
            if (status != 0 || retLen < 176 || nint.Size != 8)
                return false;

            long zeroPages = Marshal.ReadInt64(buf, 0);
            long freePages = Marshal.ReadInt64(buf, 8);
            long modPages = Marshal.ReadInt64(buf, 16);
            long modNoWritePages = Marshal.ReadInt64(buf, 24);
            long standbyPages = 0;
            // PageCountByPriority[8] starts at offset 40 (5 * 8)
            for (int p = 0; p < 8; p++)
                standbyPages += Marshal.ReadInt64(buf, 40 + p * 8);

            freeMb = (zeroPages + freePages) * pageSize / (1024 * 1024);
            modifiedMb = (modPages + modNoWritePages) * pageSize / (1024 * 1024);
            standbyMb = standbyPages * pageSize / (1024 * 1024);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed class Win32WindowProvider : IWindowProvider
{
    public IReadOnlyList<AppWindowInfo> GetApplicationWindows()
    {
        var results = new List<AppWindowInfo>();
        uint currentSession = 0;
        ProcessIdToSessionId((uint)Environment.ProcessId, out currentSession);
        int selfPid = Environment.ProcessId;

        EnumWindowsProc callback = (hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;

            long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                return true;

            nint owner = GetWindow(hWnd, GW_OWNER);
            if (owner != nint.Zero && (exStyle & WS_EX_APPWINDOW) == 0)
                return true;

            int len = GetWindowTextLengthW(hWnd);
            if (len <= 0)
                return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == 0 || pid == selfPid)
                return true;

            if (ProcessIdToSessionId(pid, out uint winSession) && winSession != currentSession)
                return true;

            var buf = new char[len + 2];
            int copied = GetWindowTextW(hWnd, buf, buf.Length);
            if (copied <= 0)
                return true;

            string title = new string(buf, 0, copied).Trim();
            if (string.IsNullOrEmpty(title) || title == "Program Manager")
                return true;

            bool hung = IsHungAppWindow(hWnd);
            string procName = string.Empty;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                procName = p.ProcessName;
            }
            catch { }

            results.Add(new AppWindowInfo(
                hWnd,
                title,
                hung ? AppWindowStatus.NotResponding : AppWindowStatus.Running,
                (int)pid,
                procName));
            return true;
        };

        EnumWindows(callback, nint.Zero);
        GC.KeepAlive(callback);
        return results;
    }

    public OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung)
    {
        if (windowHandle != nint.Zero)
        {
            // HungAppTimeout default in Windows 7 is 5000 ms (PDF pp. 10-11)
            uint timeoutMs = forceIfHung ? 1500u : 5000u;
            nint res = SendMessageTimeoutW(windowHandle, WM_CLOSE, 0, 0, SMTO_ABORTIFHUNG, timeoutMs, out _);
            if (res != nint.Zero)
                return new OperationResult(true, "WM_CLOSE acknowledged.");
        }

        if (forceIfHung && ownerPid > 4)
        {
            try
            {
                using var p = Process.GetProcessById(ownerPid);
                p.Kill();
                return new OperationResult(true, "Terminated unresponsive task.");
            }
            catch (Exception ex)
            {
                return new OperationResult(false, ex.Message);
            }
        }

        return new OperationResult(false, Localizer.Instance["App_Status_NotResponding"]);
    }

    public OperationResult SwitchToWindow(nint windowHandle)
    {
        if (windowHandle == nint.Zero)
            return new OperationResult(false, "Invalid window handle.");

        ShowWindow(windowHandle, SW_RESTORE);
        SwitchToThisWindow(windowHandle, true);
        SetForegroundWindow(windowHandle);
        return new OperationResult(true, "OK");
    }

    public OperationResult BringToFront(nint windowHandle)
    {
        if (windowHandle == nint.Zero)
            return new OperationResult(false, "Invalid window handle.");

        ShowWindow(windowHandle, SW_RESTORE);
        BringWindowToTop(windowHandle);
        SetForegroundWindow(windowHandle);
        return new OperationResult(true, "OK");
    }

    public OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode)
    {
        if (windowHandles.Count == 0)
            return new OperationResult(false, "No windows selected.");

        var arr = windowHandles.ToArray();
        switch (mode)
        {
            case WindowArrangeMode.Cascade:
                foreach (var h in arr) ShowWindow(h, SW_RESTORE);
                CascadeWindows(nint.Zero, 0, nint.Zero, (uint)arr.Length, arr);
                break;
            case WindowArrangeMode.TileHorizontally:
                foreach (var h in arr) ShowWindow(h, SW_RESTORE);
                TileWindows(nint.Zero, MDITILE_HORIZONTAL, nint.Zero, (uint)arr.Length, arr);
                break;
            case WindowArrangeMode.TileVertically:
                foreach (var h in arr) ShowWindow(h, SW_RESTORE);
                TileWindows(nint.Zero, MDITILE_VERTICAL, nint.Zero, (uint)arr.Length, arr);
                break;
            case WindowArrangeMode.Minimize:
                foreach (var h in arr) ShowWindow(h, SW_MINIMIZE);
                break;
            case WindowArrangeMode.Maximize:
                foreach (var h in arr) ShowWindow(h, SW_MAXIMIZE);
                break;
            case WindowArrangeMode.BringToFront:
                BringToFront(arr[0]);
                break;
        }
        return new OperationResult(true, "OK");
    }

    public OperationResult StartNewTask(string command, bool runAsAdmin)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new OperationResult(false, "Empty command.");

        try
        {
            var (fileName, args) = SplitCommandLine(command.Trim());
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = true
            };
            if (runAsAdmin)
                psi.Verb = "runas";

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
        // Classic secret Windows XP / Windows 7 Task Manager Ctrl+New Task hatch (PDF p. 6): directly spawns cmd.exe
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true });
            return new OperationResult(true, "cmd.exe");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    internal static (string FileName, string Arguments) SplitCommandLine(string input)
    {
        if (input.StartsWith('"'))
        {
            int endQuote = input.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return (input[1..endQuote], input[(endQuote + 1)..].Trim());
            }
        }

        if (File.Exists(input) || Directory.Exists(input))
            return (input, string.Empty);

        int space = input.IndexOf(' ');
        return space > 0
            ? (input[..space], input[(space + 1)..].Trim())
            : (input, string.Empty);
    }
}

[SupportedOSPlatform("windows")]
internal sealed class Win32ServiceProvider : IServiceProviderBackend
{
    private readonly ConcurrentDictionary<string, (string Group, bool IsDisabled)> _configCache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ServiceInfo> GetServices()
    {
        var results = new List<ServiceInfo>(256);
        nint hScm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
        if (hScm == nint.Zero)
            return results;

        try
        {
            uint resume = 0;
            EnumServicesStatusExW(hScm, 0, SERVICE_WIN32, SERVICE_STATE_ALL, nint.Zero, 0, out uint bytesNeeded, out _, ref resume, null);
            if (bytesNeeded == 0)
                return results;

            uint alloc = bytesNeeded + 4096;
            nint buf = Marshal.AllocHGlobal((int)alloc);
            try
            {
                resume = 0;
                if (!EnumServicesStatusExW(hScm, 0, SERVICE_WIN32, SERVICE_STATE_ALL, buf, alloc, out _, out uint count, ref resume, null))
                    return results;

                int itemSize = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESSW>();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESSW>(buf + i * itemSize);
                    string name = Marshal.PtrToStringUni(item.lpServiceName) ?? string.Empty;
                    string displayName = Marshal.PtrToStringUni(item.lpDisplayName) ?? name;
                    int? pid = item.ServiceStatusProcess.dwProcessId > 0
                        ? (int)item.ServiceStatusProcess.dwProcessId
                        : null;

                    var status = item.ServiceStatusProcess.dwCurrentState switch
                    {
                        1 => ServiceRunStatus.Stopped,
                        2 => ServiceRunStatus.StartPending,
                        3 => ServiceRunStatus.StopPending,
                        4 => ServiceRunStatus.Running,
                        7 => ServiceRunStatus.Paused,
                        _ => ServiceRunStatus.Unknown
                    };

                    var (group, isDisabled) = GetCachedServiceConfig(hScm, name);
                    results.Add(new ServiceInfo(name, pid, displayName, status, group, isDisabled));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            CloseServiceHandle(hScm);
        }

        return results;
    }

    public OperationResult StartService(string serviceName)
    {
        nint hScm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (hScm == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            nint hSvc = OpenServiceW(hScm, serviceName, SERVICE_START | SERVICE_QUERY_CONFIG);
            if (hSvc == nint.Zero)
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

            try
            {
                if (!StartServiceW(hSvc, 0, nint.Zero))
                    return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return new OperationResult(true, "OK");
            }
            finally
            {
                CloseServiceHandle(hSvc);
            }
        }
        finally
        {
            CloseServiceHandle(hScm);
        }
    }

    public OperationResult StopService(string serviceName)
    {
        nint hScm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (hScm == nint.Zero)
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

        try
        {
            nint hSvc = OpenServiceW(hScm, serviceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (hSvc == nint.Zero)
                return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);

            try
            {
                if (!ControlService(hSvc, SERVICE_CONTROL_STOP, out _))
                    return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return new OperationResult(true, "OK");
            }
            finally
            {
                CloseServiceHandle(hSvc);
            }
        }
        finally
        {
            CloseServiceHandle(hScm);
        }
    }

    public OperationResult OpenNativeServicesManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("mmc.exe", "services.msc") { UseShellExecute = true });
            return new OperationResult(true, "services.msc");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    private (string Group, bool IsDisabled) GetCachedServiceConfig(nint hScm, string serviceName)
    {
        return _configCache.GetOrAdd(serviceName, name =>
        {
            nint hSvc = OpenServiceW(hScm, name, SERVICE_QUERY_CONFIG);
            if (hSvc == nint.Zero)
                return (string.Empty, false);

            try
            {
                QueryServiceConfigW(hSvc, nint.Zero, 0, out uint needed);
                if (needed == 0 || needed > 16384)
                    return (string.Empty, false);

                nint ptr = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!QueryServiceConfigW(hSvc, ptr, needed, out _))
                        return (string.Empty, false);

                    var cfg = Marshal.PtrToStructure<QUERY_SERVICE_CONFIGW>(ptr);
                    string grp = cfg.lpLoadOrderGroup != nint.Zero
                        ? (Marshal.PtrToStringUni(cfg.lpLoadOrderGroup) ?? string.Empty)
                        : string.Empty;

                    // Extract svchost -k <GroupName> if LoadOrderGroup is empty (like Windows 7 Service Group column!)
                    if (string.IsNullOrEmpty(grp) && cfg.lpBinaryPathName != nint.Zero)
                    {
                        string bin = Marshal.PtrToStringUni(cfg.lpBinaryPathName) ?? string.Empty;
                        int idx = bin.IndexOf(" -k ", StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0)
                        {
                            string rest = bin[(idx + 4)..].Trim();
                            int sp = rest.IndexOf(' ');
                            grp = sp > 0 ? rest[..sp] : rest;
                        }
                    }

                    return (grp, cfg.dwStartType == SERVICE_DISABLED);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            finally
            {
                CloseServiceHandle(hSvc);
            }
        });
    }
}

[SupportedOSPlatform("windows")]
internal sealed class Win32UserSessionProvider : IUserSessionProvider
{
    public IReadOnlyList<UserSessionInfo> GetUserSessions()
    {
        var list = new List<UserSessionInfo>();
        uint currentSession = 0;
        ProcessIdToSessionId((uint)Environment.ProcessId, out currentSession);

        if (WTSEnumerateSessionsW(nint.Zero, 0, 1, out nint ppInfo, out uint count) && ppInfo != nint.Zero)
        {
            try
            {
                int size = Marshal.SizeOf<WTS_SESSION_INFOW>();
                for (int i = 0; i < count; i++)
                {
                    var s = Marshal.PtrToStructure<WTS_SESSION_INFOW>(ppInfo + i * size);
                    string user = QueryWtsString(s.SessionId, 5); // WTSUserName = 5
                    if (string.IsNullOrWhiteSpace(user))
                        continue;

                    string station = s.pWinStationName != nint.Zero
                        ? (Marshal.PtrToStringUni(s.pWinStationName) ?? string.Empty)
                        : QueryWtsString(s.SessionId, 6); // WTSWinStationName = 6
                    string client = QueryWtsString(s.SessionId, 10); // WTSClientName = 10

                    string status = MapWtsState(s.State);
                    list.Add(new UserSessionInfo(
                        user,
                        s.SessionId,
                        status,
                        client,
                        string.IsNullOrEmpty(station) ? "Console" : station,
                        s.SessionId == (int)currentSession));
                }
            }
            finally
            {
                WTSFreeMemory(ppInfo);
            }
        }

        if (list.Count == 0)
        {
            list.Add(new UserSessionInfo(
                Environment.UserName,
                (int)currentSession,
                Localizer.Instance.Language == AppLanguage.Russian ? "Активен" : "Active",
                string.Empty,
                "Console",
                true));
        }

        return list;
    }

    public OperationResult DisconnectSession(int sessionId)
    {
        if (!WTSDisconnectSession(nint.Zero, sessionId, false))
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);
        return new OperationResult(true, "OK");
    }

    public OperationResult LogoffSession(int sessionId)
    {
        if (!WTSLogoffSession(nint.Zero, sessionId, false))
            return new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message, RequiresElevation: true);
        return new OperationResult(true, "OK");
    }

    public OperationResult SendMessage(int sessionId, string title, string message)
    {
        bool ok = WTSSendMessageW(
            nint.Zero,
            sessionId,
            title,
            (uint)(title.Length * 2),
            message,
            (uint)(message.Length * 2),
            0x00000040, // MB_ICONINFORMATION
            0,
            out _,
            false);

        return ok
            ? new OperationResult(true, "OK")
            : new OperationResult(false, new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    public OperationResult ConnectSession(int sessionId)
    {
        try
        {
            Process.Start(new ProcessStartInfo("tscon.exe", $"{sessionId}") { UseShellExecute = true });
            return new OperationResult(true, "OK");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public OperationResult RemoteControlSession(int sessionId)
    {
        try
        {
            Process.Start(new ProcessStartInfo("mstsc.exe", $"/shadow:{sessionId} /control") { UseShellExecute = true });
            return new OperationResult(true, "OK");
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    private static string QueryWtsString(int sessionId, int infoClass)
    {
        if (WTSQuerySessionInformationW(nint.Zero, sessionId, infoClass, out nint buf, out uint bytes) && buf != nint.Zero)
        {
            try
            {
                return bytes >= 2 ? (Marshal.PtrToStringUni(buf) ?? string.Empty) : string.Empty;
            }
            finally
            {
                WTSFreeMemory(buf);
            }
        }
        return string.Empty;
    }

    private static string MapWtsState(int state)
    {
        bool ru = Localizer.Instance.Language == AppLanguage.Russian;
        return state switch
        {
            0 => ru ? "Активен" : "Active",
            1 => ru ? "Подключен" : "Connected",
            4 => ru ? "Отключен" : "Disconnected",
            _ => ru ? "Ожидание" : "Idle"
        };
    }
}
