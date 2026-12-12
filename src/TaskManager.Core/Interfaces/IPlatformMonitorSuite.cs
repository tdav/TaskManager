using TaskManager.Core.Models;

namespace TaskManager.Core.Interfaces;

public interface IProcessProvider
{
    bool IsElevated { get; }
    string CurrentUserName { get; }
    IReadOnlyList<ProcessRawSample> GetProcesses(bool includeAllUsers);
    OperationResult TerminateProcess(int pid, bool killTree);
    OperationResult SetPriority(int pid, ProcessPriorityLevel priority);
    ProcessorAffinityInfo? GetAffinity(int pid);
    OperationResult SetAffinity(int pid, int processorGroup, ulong affinityMask);
    OperationResult SetUacVirtualization(int pid, bool enabled);
    OperationResult CreateDumpFile(int pid, string processName);
    OperationResult OpenFileLocation(string imagePath);
    OperationResult OpenFileProperties(string imagePath);
    OperationResult RestartElevated(string[] args);
}

public interface IPerformanceProvider
{
    SystemPerformanceRawSample GetSystemPerformance();
}

public interface IWindowProvider
{
    bool ShowEmptyApplicationsTab => true;
    IReadOnlyList<AppWindowInfo> GetApplicationWindows();
    OperationResult EndWindowTask(nint windowHandle, int ownerPid, bool forceIfHung);
    OperationResult SwitchToWindow(nint windowHandle);
    OperationResult BringToFront(nint windowHandle);
    OperationResult ArrangeWindows(IReadOnlyList<nint> windowHandles, WindowArrangeMode mode);
    OperationResult StartNewTask(string command, bool runAsAdmin);
    OperationResult OpenSystemTerminal();
}

public interface IServiceProviderBackend
{
    IReadOnlyList<ServiceInfo> GetServices();
    OperationResult StartService(string serviceName);
    OperationResult StopService(string serviceName);
    OperationResult OpenNativeServicesManager();
}

public interface INetworkProvider
{
    IReadOnlyList<NetworkAdapterRawSample> GetNetworkAdapters();
}

public interface IUserSessionProvider
{
    IReadOnlyList<UserSessionInfo> GetUserSessions();
    OperationResult DisconnectSession(int sessionId);
    OperationResult LogoffSession(int sessionId);
    OperationResult SendMessage(int sessionId, string title, string message);
    OperationResult ConnectSession(int sessionId);
    OperationResult RemoteControlSession(int sessionId);
}

public interface IProcessNetworkProvider : IDisposable
{
    ProcessNetworkSample Sample(IReadOnlyList<ProcessRawSample> processes);
}

public interface IProcessAcceleratorProvider : IDisposable
{
    AcceleratorSample Sample(IReadOnlyList<ProcessRawSample> processes, bool resetBaseline = false);
}

public interface INpuTelemetryProvider
{
    string? DeviceName { get; }
    NpuTelemetrySnapshot SampleNpu(bool resetBaseline, bool extended);
}

public interface IExtendedNpuMonitoring
{
    bool Configure(bool enabled);
}

public interface IPlatformMonitorSuite
{
    string PlatformName { get; }
    IProcessProvider Processes { get; }
    IPerformanceProvider Performance { get; }
    IWindowProvider Windows { get; }
    IServiceProviderBackend Services { get; }
    INetworkProvider Network { get; }
    IProcessNetworkProvider? ProcessNetwork => null;
    IProcessAcceleratorProvider? Accelerators => null;
    INpuTelemetryProvider? Npu => Accelerators as INpuTelemetryProvider;
    IUserSessionProvider Users { get; }
}
