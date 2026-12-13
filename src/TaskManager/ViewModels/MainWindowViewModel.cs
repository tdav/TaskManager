using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly MonitoringEngine _engine;
    private readonly SettingsService _settingsService;
    private readonly TaskManagerSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private int _isPolling;
    private bool _disposed;

    public Localizer Loc => Localizer.Instance;
    public MonitoringEngine Engine => _engine;
    public IPlatformMonitorSuite Platform => _engine.Platform;
    public TaskManagerSettings Settings => _settings;

    // Events for View interactions (dialogs, notifications, DataGrid column rebuilds, minimize on use, tray updates)
    public event Action? LayoutReset;
    public event Action? ProcessColumnsChanged;
    public event Action? NetworkColumnsChanged;
    public event Action? UserColumnsChanged;
    public event Action? BeforeTablesSync;
    public event Action? AfterTablesSync;
    public event Action? ServiceSortKeysChanged;
    public event Action? ProcessMetricSortKeysChanged;
    public event Action<MonitoringTickSnapshot>? TickUpdated;
    public event Action? RequestMinimizeWindow;
    public event Action? RequestExitApplication;
    public event Func<string, string, Task<bool>>? RequestConfirmationAsync;
    public event Func<string, string, Task>? RequestMessageDialogAsync;
    public event Func<bool, Task>? RequestNewTaskDialogAsync;
    public event Func<Task>? RequestSelectColumnsDialogAsync;
    public event Func<ProcessSnapshot, Task>? RequestSetAffinityDialogAsync;
    public event Func<ProcessSnapshot, Task>? RequestProcessPropertiesDialogAsync;
    public event Func<UserSessionInfo, Task>? RequestSendMessageDialogAsync;
    public event Func<Task>? RequestResourceMonitorWindowAsync;
    public event Func<bool, Task>? RequestHelpOrAboutDialogAsync;

    // Window & Navigation State
    [ObservableProperty]
    private string _windowTitle = "Диспетчер задач";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApplicationsTab))]
    [NotifyPropertyChangedFor(nameof(IsProcessesTab))]
    [NotifyPropertyChangedFor(nameof(IsServicesTab))]
    [NotifyPropertyChangedFor(nameof(IsPerformanceTab))]
    [NotifyPropertyChangedFor(nameof(IsNetworkingTab))]
    [NotifyPropertyChangedFor(nameof(IsUsersTab))]
    [NotifyPropertyChangedFor(nameof(CanSelectColumns))]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApplicationsTabVisible))]
    private bool _hasApplicationsTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNormalChromeVisible))]
    [NotifyPropertyChangedFor(nameof(IsApplicationsTabVisible))]
    private bool _isTinyFootprintMode;

    public bool IsNormalChromeVisible => !IsTinyFootprintMode;
    public bool IsApplicationsTabVisible => HasApplicationsTab && IsNormalChromeVisible;

    [ObservableProperty]
    private bool _alwaysOnTop;

    [ObservableProperty]
    private bool _minimizeOnUse;

    [ObservableProperty]
    private bool _hideWhenMinimized;

    [ObservableProperty]
    private bool _show16BitTasks;

    [ObservableProperty]
    private bool _uxPlusEnabled;

    private bool isDarkMode;

    public bool IsDarkMode
    {
        get => this.isDarkMode;
        set
        {
            if (SetProperty(ref this.isDarkMode, value))
            {
                _settings.IsDarkMode = value;
                OnPropertyChanged(nameof(IsLightMode));
                ApplyApplicationThemeVariant(value);
            }
        }
    }

    public bool IsLightMode => !IsDarkMode;

    public IconDesign IconDesign
    {
        get => _settings.IconDesign;
        set
        {
            if (value == _settings.IconDesign || !Enum.IsDefined(value)) return;
            _settings.IconDesign = value;
            OnPropertyChanged();
            ScheduleSave();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpeedHigh))]
    [NotifyPropertyChangedFor(nameof(IsSpeedNormal))]
    [NotifyPropertyChangedFor(nameof(IsSpeedLow))]
    [NotifyPropertyChangedFor(nameof(IsSpeedPaused))]
    private UpdateSpeed _currentUpdateSpeed;

    public bool IsSpeedHigh => CurrentUpdateSpeed == UpdateSpeed.High;
    public bool IsSpeedNormal => CurrentUpdateSpeed == UpdateSpeed.Normal;
    public bool IsSpeedLow => CurrentUpdateSpeed == UpdateSpeed.Low;
    public bool IsSpeedPaused => CurrentUpdateSpeed == UpdateSpeed.Paused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCpuHistoryAllInOne))]
    private bool _cpuHistoryPerCore;

    public bool IsCpuHistoryAllInOne => !CpuHistoryPerCore;

    [ObservableProperty]
    private bool _showKernelTimes;

    [ObservableProperty]
    private bool _networkTabAlwaysActive;

    [ObservableProperty]
    private bool _networkShowCumulativeData;

    [ObservableProperty]
    private bool _networkShowBytesTotal;

    [ObservableProperty]
    private bool _networkShowBytesSent;

    [ObservableProperty]
    private bool _networkShowBytesReceived;

    [ObservableProperty]
    private bool _isCtrlFreezeActive;

    [ObservableProperty]
    private int _gridScrollOffset;

    // Context-sensitive tab booleans (PDF p. 5)
    public bool IsApplicationsTab => SelectedTabIndex == 0;
    public bool IsProcessesTab => SelectedTabIndex == 1;
    public bool IsServicesTab => SelectedTabIndex == 2;
    public bool IsPerformanceTab => SelectedTabIndex == 3;
    public bool IsNetworkingTab => SelectedTabIndex == 4;
    public bool IsUsersTab => false;
    public bool CanSelectColumns => IsProcessesTab || IsNetworkingTab;

    // Status Bar
    [ObservableProperty]
    private string _statusProcessesText = "Процессов: 0";

    [ObservableProperty]
    private string _statusCpuText = "Загрузка ЦП: 0%";

    [ObservableProperty]
    private string _statusMemoryText = "Физическая память: 0%";

    [ObservableProperty]
    private string _notificationBanner = string.Empty;

    // Tab 1: Applications
    private readonly Dictionary<nint, ApplicationRowViewModel> applicationRowsByHandle = [];
    public ObservableCollection<ApplicationRowViewModel> Applications { get; } = [];

    [ObservableProperty]
    private ApplicationRowViewModel? _selectedApplication;

    // Tab 2: Processes
    private readonly ObservableCollection<ProcessSnapshot> filteredProcessRows = [];
    private readonly Dictionary<int, ProcessSnapshot> processRowsByPid = [];

    [ObservableProperty]
    private IReadOnlyList<ProcessSnapshot> _allProcesses = [];

    public IReadOnlyList<ProcessSnapshot> FilteredProcesses => this.filteredProcessRows;

    [ObservableProperty]
    private ProcessSnapshot? _selectedProcess;

    [ObservableProperty]
    private bool _showAllUsersProcesses;

    private bool showProcessesAsTree;

    public bool ShowProcessesAsTree
    {
        get => this.showProcessesAsTree;
        set
        {
            if (SetProperty(ref this.showProcessesAsTree, value))
            {
                _settings.ShowProcessesAsTree = value;
                BeforeTablesSync?.Invoke();
                try
                {
                    ApplyProcessFilter();
                }
                finally
                {
                    AfterTablesSync?.Invoke();
                }
            }
        }
    }

    [ObservableProperty]
    private string _processSearchQuery = string.Empty;

    // Tab 3: Services
    private readonly Dictionary<string, ServiceRowViewModel> serviceRowsByName = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<ServiceRowViewModel> Services { get; } = [];

    [ObservableProperty]
    private ServiceRowViewModel? _selectedService;

    private int? _highlightedServicePid;

    // Tab 4: Performance
    private bool _resetAcceleratorBaseline;
    public bool HasNpu => Platform.Npu?.DeviceName is not null;
    public bool CanConfigureNpu => HasNpu && Platform.Npu is IExtendedNpuMonitoring;
    public bool ExtendedNpuMonitoring => _settings.ExtendedNpuMonitoring;

    [ObservableProperty] private double _gpuActivity;
    [ObservableProperty] private string _gpuMeterText = "—";
    [ObservableProperty] private IReadOnlyList<double> _gpuHistory = [];

    [ObservableProperty] private double _npuActivity;
    [ObservableProperty] private string _npuMeterText = "—";
    [ObservableProperty] private string _npuDetails = string.Empty;
    [ObservableProperty] private IReadOnlyList<double> _npuHistory = [];

    private void UpdateNpu(NpuTelemetrySnapshot? sample)
    {
        if (!HasNpu) return;
        NpuActivity = sample?.ActivityPercent ?? 0;
        NpuMeterText = sample?.ActivityPercent is double value ? $"{value:0.#}%" : "—";
        var details = new List<string> { Platform.Npu!.DeviceName! };
        if (sample?.ActivityPercent is null) details.Add(Loc["Npu_Unavailable"]);
        if (sample?.PowerWatts is double watts) details.Add($"{watts:0.###} {Loc["Npu_Watts"]}");
        if (sample?.FrequencyMHz is double mhz) details.Add($"{mhz:0} {Loc["Npu_MHz"]}");
        if (ExtendedNpuMonitoring && sample?.PowerWatts == null && sample?.FrequencyMHz == null)
            details.Add(Loc["Npu_Pending"]);
        NpuDetails = string.Join("  ·  ", details) + "\n" + Loc["Npu_Tip"];
    }

    [RelayCommand]
    private async Task ToggleNpuMonitoringAsync()
    {
        if (Platform.Npu is not IExtendedNpuMonitoring monitoring) return;
        // Restore the current check mark while confirmation is pending.
        OnPropertyChanged(nameof(ExtendedNpuMonitoring));
        bool enable = !ExtendedNpuMonitoring;
        if (enable && (RequestConfirmationAsync == null ||
            !await RequestConfirmationAsync(Loc["Npu_Extended"], Loc["Npu_Confirm"]))) return;
        if (!monitoring.Configure(enable))
        {
            if (RequestMessageDialogAsync != null)
                await RequestMessageDialogAsync(Loc["Npu_Extended"], Loc["Npu_Error"]);
            return;
        }
        _settings.ExtendedNpuMonitoring = enable;
        OnPropertyChanged(nameof(ExtendedNpuMonitoring));
        SaveSettings();
        await RefreshSnapshotAsync(true);
    }

    [ObservableProperty]
    private double _cpuUsagePercent;

    [ObservableProperty]
    private double _kernelUsagePercent;

    [ObservableProperty]
    private string _cpuMeterText = "0%";

    [ObservableProperty]
    private IReadOnlyList<double> _cpuTotalHistory = [];

    [ObservableProperty]
    private IReadOnlyList<double> _cpuKernelHistory = [];

    public ObservableCollection<CoreGraphItemViewModel> PerCoreGraphs { get; } = [];
    public int CpuGraphColumns => Math.Max(1, (int)Math.Ceiling(Math.Sqrt(PerCoreGraphs.Count)));
    public int CpuGraphRows => (PerCoreGraphs.Count + CpuGraphColumns - 1) / CpuGraphColumns;

    [ObservableProperty]
    private double _memoryUsedPercent;

    [ObservableProperty]
    private string _memoryMeterText = "0 МБ";

    [ObservableProperty]
    private IReadOnlyList<double> _memoryPercentHistory = [];

    // 11 numeric counters on Performance tab (PDF pp. 27-29)
    [ObservableProperty] private long _physTotalMb;
    [ObservableProperty] private long _physCachedMb;
    [ObservableProperty] private long _physAvailableMb;
    [ObservableProperty] private long _physFreeMb;
    [ObservableProperty] private long _physInUseMb;
    [ObservableProperty] private long _physModifiedMb;
    [ObservableProperty] private long _physStandbyMb;
    [ObservableProperty] private long _physHardwareReservedMb;
    [ObservableProperty] private long _kernelPagedMb;
    [ObservableProperty] private long _kernelNonPagedMb;
    [ObservableProperty] private string _sysHandles = "0";
    [ObservableProperty] private string _sysThreads = "0";
    [ObservableProperty] private string _sysProcesses = "0";
    [ObservableProperty] private string _sysUpTime = "0:00:00:00";
    [ObservableProperty] private string _sysCommitText = "0 / 0";

    // Tab 5: Networking
    private readonly ObservableCollection<NetworkAdapterSnapshot> networkAdapterRows = [];
    private readonly Dictionary<string, NetworkAdapterSnapshot> networkRowsById = new(StringComparer.Ordinal);
    public ObservableCollection<NetworkAdapterGraphViewModel> AdapterGraphs { get; } = [];

    public IReadOnlyList<NetworkAdapterSnapshot> NetworkAdapters => this.networkAdapterRows;

    [ObservableProperty]
    private NetworkAdapterSnapshot? _selectedNetworkAdapter;

    // Tab 6: Users
    private readonly ObservableCollection<UserSessionInfo> userSessionRows = [];
    public IReadOnlyList<UserSessionInfo> Users => this.userSessionRows;

    [ObservableProperty]
    private UserSessionInfo? _selectedUser;

    private bool isTableScrollActive;
    private bool hasDeferredTableSnapshot;

    public bool IsTableScrollActive => this.isTableScrollActive;

    public MonitoringTickSnapshot? LatestSnapshot { get; private set; }

    public MainWindowViewModel(
        MonitoringEngine engine,
        SettingsService settingsService,
        TaskManagerSettings settings,
        bool startTimer = true)
    {
        _engine = engine;
        _settingsService = settingsService;
        _settings = settings;

        Loc.Language = _settings.Language;
        _hasApplicationsTab = Platform.Windows.ShowEmptyApplicationsTab;
        _saveTimer.Tick += (_, _) => SaveSettings();
        _isTinyFootprintMode = _settings.TinyFootprint;
        UpdateNpu(null);
        _selectedTabIndex = Math.Clamp(_settings.LastSelectedTabIndex, 0, 4);
        if (!_hasApplicationsTab && _selectedTabIndex == 0)
            _selectedTabIndex = 1;
        _alwaysOnTop = _settings.AlwaysOnTop;
        _minimizeOnUse = _settings.MinimizeOnUse;
        _hideWhenMinimized = _settings.HideWhenMinimized;
        _show16BitTasks = _settings.Show16BitTasks;
        _uxPlusEnabled = _settings.UxPlusEnabled;
        this.isDarkMode = _settings.IsDarkMode;
        ApplyApplicationThemeVariant(this.isDarkMode);
        _currentUpdateSpeed = _settings.UpdateSpeed;
        _cpuHistoryPerCore = _settings.CpuHistoryPerCore;
        _showKernelTimes = _settings.ShowKernelTimes;
        _networkTabAlwaysActive = _settings.NetworkTabAlwaysActive;
        _networkShowCumulativeData = _settings.NetworkShowCumulativeData;
        _networkShowBytesTotal = _settings.NetworkShowBytesTotal;
        _networkShowBytesSent = _settings.NetworkShowBytesSent;
        _networkShowBytesReceived = _settings.NetworkShowBytesReceived;
        _showAllUsersProcesses = _settings.ShowAllUsersProcesses || Platform.Processes.IsElevated;
        this.showProcessesAsTree = _settings.ShowProcessesAsTree;

        UpdateWindowTitle();

        _timer = new DispatcherTimer();
        _timer.Tick += OnTimerTick;
        ConfigureTimer();

        if (!startTimer)
            _timer.Stop();
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        _settings.LastSelectedTabIndex = value;
        ScheduleSave();
        if (value == 4)
            _engine.ActivateNetworkTab();
    }

    public void CycleTab(int step)
    {
        int nextTab = (SelectedTabIndex + step + 5) % 5;
        SelectedTabIndex = nextTab == 0 && !HasApplicationsTab
            ? (nextTab + step + 5) % 5
            : nextTab;
    }

    partial void OnAlwaysOnTopChanged(bool value) => _settings.AlwaysOnTop = value;
    partial void OnMinimizeOnUseChanged(bool value) => _settings.MinimizeOnUse = value;
    partial void OnHideWhenMinimizedChanged(bool value) => _settings.HideWhenMinimized = value;
    partial void OnShow16BitTasksChanged(bool value) => _settings.Show16BitTasks = value;
    partial void OnUxPlusEnabledChanged(bool value)
    {
        _settings.UxPlusEnabled = value;
        ApplyProcessFilter();
        foreach (var g in AdapterGraphs) g.AutoScale = value;
    }

    partial void OnCurrentUpdateSpeedChanged(UpdateSpeed value)
    {
        if (_settings.UpdateSpeed == UpdateSpeed.Paused) _resetAcceleratorBaseline = true;
        _settings.UpdateSpeed = value;
        ConfigureTimer();
    }

    partial void OnCpuHistoryPerCoreChanged(bool value) => _settings.CpuHistoryPerCore = value;

    partial void OnShowKernelTimesChanged(bool value)
    {
        _settings.ShowKernelTimes = value;
        foreach (var c in PerCoreGraphs)
            c.ShowKernelTimes = value;
    }

    partial void OnNetworkTabAlwaysActiveChanged(bool value)
    {
        _settings.NetworkTabAlwaysActive = value;
        if (value) _engine.ActivateNetworkTab();
    }

    partial void OnNetworkShowCumulativeDataChanged(bool value)
    {
        _settings.NetworkShowCumulativeData = value;
        _ = RefreshSnapshotAsync();
    }

    partial void OnNetworkShowBytesTotalChanged(bool value)
    {
        _settings.NetworkShowBytesTotal = value;
        foreach (var g in AdapterGraphs) g.ShowTotal = value;
    }

    partial void OnNetworkShowBytesSentChanged(bool value)
    {
        _settings.NetworkShowBytesSent = value;
        foreach (var g in AdapterGraphs) g.ShowSent = value;
    }

    partial void OnNetworkShowBytesReceivedChanged(bool value)
    {
        _settings.NetworkShowBytesReceived = value;
        foreach (var g in AdapterGraphs) g.ShowReceived = value;
    }

    partial void OnShowAllUsersProcessesChanged(bool value)
    {
        _settings.ShowAllUsersProcesses = value;
        _ = RefreshSnapshotAsync();
    }

    partial void OnProcessSearchQueryChanged(string value) => ApplyProcessFilter();

    partial void OnIsCtrlFreezeActiveChanged(bool value)
    {
        if (!value && !this.isTableScrollActive && LatestSnapshot is not null)
        {
            // Unfreezing immediately applies latest buffered processes
            BeforeTablesSync?.Invoke();
            try
            {
                ApplyProcessesSnapshot(LatestSnapshot.Processes);
            }
            finally
            {
                AfterTablesSync?.Invoke();
            }
        }
        UpdateStatusBarStrings();
    }

    public void SetTableScrollInteraction(bool active)
    {
        if (this.isTableScrollActive == active)
            return;

        this.isTableScrollActive = active;
        if (!active && this.hasDeferredTableSnapshot && LatestSnapshot is not null)
        {
            this.hasDeferredTableSnapshot = false;
            SyncTablesOnUiThread(LatestSnapshot, forceEvenIfFrozen: false);
        }
    }

    private void ConfigureTimer()
    {
        int ms = MonitoringEngine.GetIntervalMilliseconds(CurrentUpdateSpeed);
        if (ms <= 0)
        {
            _timer.Stop();
        }
        else
        {
            _timer.Interval = TimeSpan.FromMilliseconds(ms);
            if (!_disposed)
                _timer.Start();
        }
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        await RefreshSnapshotAsync();
    }

    [RelayCommand]
    public async Task RefreshNowAsync()
    {
        await RefreshSnapshotAsync(forceEvenIfFrozen: true);
    }

    public async Task RefreshSnapshotAsync(bool forceEvenIfFrozen = false)
    {
        if (Interlocked.Exchange(ref _isPolling, 1) == 1)
            return;

        try
        {
            bool allUsers = ShowAllUsersProcesses;
            bool netAlways = NetworkTabAlwaysActive;
            bool netCum = NetworkShowCumulativeData;
            bool netOpen = IsNetworkingTab;

            bool resetAccelerators = _resetAcceleratorBaseline;
            _resetAcceleratorBaseline = false;
            bool extended = ExtendedNpuMonitoring;
            var snap = await Task.Run(() => _engine.Poll(allUsers, netAlways, netCum, netOpen, extended, resetAccelerators));
            if (_disposed) return;

            if (Dispatcher.UIThread.CheckAccess())
                ApplySnapshotOnUiThread(snap, forceEvenIfFrozen);
            else
                await Dispatcher.UIThread.InvokeAsync(() => ApplySnapshotOnUiThread(snap, forceEvenIfFrozen));
        }
        finally
        {
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    public void ApplySnapshotOnUiThread(MonitoringTickSnapshot snap, bool forceEvenIfFrozen = false)
    {
        LatestSnapshot = snap;
        bool hasApplicationsTab = Platform.Windows.ShowEmptyApplicationsTab || snap.Applications.Count != 0;
        if (!hasApplicationsTab && IsApplicationsTab)
            SelectedTabIndex = 1;
        HasApplicationsTab = hasApplicationsTab;
        GridScrollOffset = (GridScrollOffset + 3) % 12;

        // 1. Performance & Status Bar ALWAYS update even if Ctrl is held on Processes table (PDF p. 10)
        var perf = snap.Performance;
        CpuUsagePercent = perf.TotalCpuPercent;
        KernelUsagePercent = perf.KernelCpuPercent;
        CpuMeterText = $"{(int)Math.Round(perf.TotalCpuPercent)}%";
        GpuActivity = snap.GpuActivityPercent ?? 0;
        GpuMeterText = snap.GpuActivityPercent is double gpu ? $"{gpu:0.#}%" : "—";
        GpuHistory = snap.GpuActivityHistory;
        UpdateNpu(snap.Npu);
        NpuHistory = snap.NpuActivityHistory;
        CpuTotalHistory = snap.CpuTotalHistory;
        CpuKernelHistory = snap.CpuKernelHistory;

        int oldCoreCount = PerCoreGraphs.Count;
        while (PerCoreGraphs.Count > snap.PerCoreTotalHistory.Count)
            PerCoreGraphs.RemoveAt(PerCoreGraphs.Count - 1);
        while (PerCoreGraphs.Count < snap.PerCoreTotalHistory.Count)
        {
            int idx = PerCoreGraphs.Count;
            PerCoreGraphs.Add(new CoreGraphItemViewModel(idx, string.Empty));
        }
        if (oldCoreCount != PerCoreGraphs.Count)
        {
            OnPropertyChanged(nameof(CpuGraphColumns));
            OnPropertyChanged(nameof(CpuGraphRows));
        }
        for (int i = 0; i < snap.PerCoreTotalHistory.Count; i++)
        {
            var cg = PerCoreGraphs[i];
            cg.TotalHistory = snap.PerCoreTotalHistory[i];
            cg.KernelHistory = snap.PerCoreKernelHistory[i];
            cg.ShowKernelTimes = ShowKernelTimes;
            cg.GridOffset = GridScrollOffset;
        }

        MemoryUsedPercent = perf.PhysicalMemoryUsedPercent;
        MemoryMeterText = perf.PhysicalUsedMb >= 1024
            ? $"{perf.PhysicalUsedMb / 1024.0:0.00} {(Loc.Language == AppLanguage.Russian ? "ГБ" : "GB")}"
            : $"{perf.PhysicalUsedMb} {(Loc.Language == AppLanguage.Russian ? "МБ" : "MB")}";
        MemoryPercentHistory = snap.MemoryUsedPercentHistory;

        PhysTotalMb = perf.TotalPhysicalMb;
        PhysCachedMb = perf.CachedMb;
        PhysAvailableMb = perf.AvailableMb;
        PhysFreeMb = perf.FreeMb;
        PhysInUseMb = perf.InUseMb;
        PhysModifiedMb = perf.ModifiedMb;
        PhysStandbyMb = perf.StandbyMb;
        PhysHardwareReservedMb = perf.HardwareReservedMb;
        KernelPagedMb = perf.KernelPagedMb;
        KernelNonPagedMb = perf.KernelNonPagedMb;
        SysHandles = ColumnDefinitions.FormatCount(perf.TotalHandles);
        SysThreads = ColumnDefinitions.FormatCount(perf.TotalThreads);
        SysProcesses = ColumnDefinitions.FormatCount(perf.TotalProcesses);
        SysUpTime = $"{perf.UpTime.Days}:{perf.UpTime.Hours:D2}:{perf.UpTime.Minutes:D2}:{perf.UpTime.Seconds:D2}";
        SysCommitText = $"{perf.CommitCurrentMb} / {perf.CommitLimitMb}";

        UpdateStatusBarStrings();
        SyncNetworkGraphs(snap.NetworkAdapters);

        if (this.isTableScrollActive && !forceEvenIfFrozen)
        {
            this.hasDeferredTableSnapshot = true;
        }
        else
        {
            this.hasDeferredTableSnapshot = false;
            SyncTablesOnUiThread(snap, forceEvenIfFrozen);
        }

        TickUpdated?.Invoke(snap);
    }

    private void SyncTablesOnUiThread(MonitoringTickSnapshot snap, bool forceEvenIfFrozen)
    {
        BeforeTablesSync?.Invoke();
        try
        {
            // 2. Applications
            SyncApplications(snap.Applications);

            // 3. Processes (frozen while holding Ctrl unless forced by F5 / Refresh Now)
            if (!IsCtrlFreezeActive || forceEvenIfFrozen)
            {
                ApplyProcessesSnapshot(snap.Processes);
            }

            // 4. Services
            SyncServices(snap.Services);

            // 5. Networking
            SyncNetworkAdapters(snap.NetworkAdapters.Where(adapter => adapter.IsOperational).ToArray());

            // 6. Users
            SyncUsers(snap.Users);
        }
        finally
        {
            AfterTablesSync?.Invoke();
        }
    }

    private void SyncApplications(IReadOnlyList<AppWindowInfo> incoming)
    {
        nint? prevAppHwnd = SelectedApplication?.WindowHandle;
        var activeHandles = new HashSet<nint>(incoming.Count);
        for (int i = 0; i < incoming.Count; i++)
            activeHandles.Add(incoming[i].WindowHandle);

        for (int i = Applications.Count - 1; i >= 0; i--)
        {
            nint handle = Applications[i].WindowHandle;
            if (!activeHandles.Contains(handle))
            {
                Applications.RemoveAt(i);
                this.applicationRowsByHandle.Remove(handle);
            }
        }

        for (int targetIdx = 0; targetIdx < incoming.Count; targetIdx++)
        {
            var info = incoming[targetIdx];
            if (this.applicationRowsByHandle.TryGetValue(info.WindowHandle, out var existing))
            {
                existing.UpdateFrom(info);
                if (targetIdx < Applications.Count && Applications[targetIdx].WindowHandle != info.WindowHandle)
                {
                    int curIdx = FindApplicationIndex(info.WindowHandle, targetIdx + 1);
                    if (curIdx > targetIdx)
                        Applications.Move(curIdx, targetIdx);
                }
            }
            else
            {
                var created = new ApplicationRowViewModel(info);
                this.applicationRowsByHandle[info.WindowHandle] = created;
                Applications.Insert(Math.Min(targetIdx, Applications.Count), created);
            }
        }

        if (prevAppHwnd.HasValue &&
            this.applicationRowsByHandle.TryGetValue(prevAppHwnd.Value, out var restoredApp) &&
            !ReferenceEquals(SelectedApplication, restoredApp))
        {
            SelectedApplication = restoredApp;
        }
    }

    private int FindApplicationIndex(nint handle, int startIndex)
    {
        for (int i = startIndex; i < Applications.Count; i++)
        {
            if (Applications[i].WindowHandle == handle)
                return i;
        }
        return -1;
    }

    private void SyncServices(IReadOnlyList<ServiceInfo> incoming)
    {
        string? prevSvcName = SelectedService?.Name;
        var activeNames = new HashSet<string>(incoming.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < incoming.Count; i++)
            activeNames.Add(incoming[i].Name);

        for (int i = Services.Count - 1; i >= 0; i--)
        {
            string name = Services[i].Name;
            if (!activeNames.Contains(name))
            {
                Services.RemoveAt(i);
                this.serviceRowsByName.Remove(name);
            }
        }

        bool sortKeysChanged = false;
        ServiceRowViewModel? highlightedFallback = null;
        for (int targetIdx = 0; targetIdx < incoming.Count; targetIdx++)
        {
            var info = incoming[targetIdx];
            bool hl = _highlightedServicePid.HasValue && info.Pid == _highlightedServicePid.Value;
            if (this.serviceRowsByName.TryGetValue(info.Name, out var existing))
            {
                sortKeysChanged |= existing.Pid != info.Pid || existing.RawStatus != info.Status
                    || existing.Description != info.Description || existing.Group != info.Group;
                existing.UpdateFrom(info, hl);
                if (targetIdx < Services.Count && !string.Equals(Services[targetIdx].Name, info.Name, StringComparison.OrdinalIgnoreCase))
                {
                    int curIdx = FindServiceIndex(info.Name, targetIdx + 1);
                    if (curIdx > targetIdx)
                        Services.Move(curIdx, targetIdx);
                }
                if (highlightedFallback is null && hl)
                    highlightedFallback = existing;
            }
            else
            {
                var created = new ServiceRowViewModel(info, hl);
                this.serviceRowsByName[info.Name] = created;
                Services.Insert(Math.Min(targetIdx, Services.Count), created);
                if (highlightedFallback is null && hl)
                    highlightedFallback = created;
            }
        }

        if (sortKeysChanged)
            ServiceSortKeysChanged?.Invoke();

        if (prevSvcName is not null && this.serviceRowsByName.TryGetValue(prevSvcName, out var restoredSvc))
        {
            if (!ReferenceEquals(SelectedService, restoredSvc))
                SelectedService = restoredSvc;
        }
        else if (SelectedService is null && highlightedFallback is not null)
        {
            SelectedService = highlightedFallback;
        }
    }

    private int FindServiceIndex(string name, int startIndex)
    {
        for (int i = startIndex; i < Services.Count; i++)
        {
            if (string.Equals(Services[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private void SyncNetworkAdapters(IReadOnlyList<NetworkAdapterSnapshot> incoming)
    {
        string? prevNetId = SelectedNetworkAdapter?.AdapterId;
        var activeIds = new HashSet<string>(incoming.Count, StringComparer.Ordinal);
        for (int i = 0; i < incoming.Count; i++)
            activeIds.Add(incoming[i].AdapterId);

        for (int i = this.networkAdapterRows.Count - 1; i >= 0; i--)
        {
            string id = this.networkAdapterRows[i].AdapterId;
            if (!activeIds.Contains(id))
            {
                this.networkAdapterRows.RemoveAt(i);
                this.networkRowsById.Remove(id);
            }
        }

        for (int targetIdx = 0; targetIdx < incoming.Count; targetIdx++)
        {
            var fresh = incoming[targetIdx];
            if (this.networkRowsById.TryGetValue(fresh.AdapterId, out var existing))
            {
                existing.UpdateFrom(fresh);
                if (targetIdx < this.networkAdapterRows.Count && this.networkAdapterRows[targetIdx].AdapterId != fresh.AdapterId)
                {
                    int curIdx = FindNetworkIndex(fresh.AdapterId, targetIdx + 1);
                    if (curIdx > targetIdx)
                        this.networkAdapterRows.Move(curIdx, targetIdx);
                }
            }
            else
            {
                var created = fresh.Clone();
                this.networkRowsById[fresh.AdapterId] = created;
                this.networkAdapterRows.Insert(Math.Min(targetIdx, this.networkAdapterRows.Count), created);
            }
        }

        if (prevNetId is not null)
        {
            this.networkRowsById.TryGetValue(prevNetId, out var restoredNet);
            SelectedNetworkAdapter = restoredNet;
        }
    }

    private int FindNetworkIndex(string adapterId, int startIndex)
    {
        for (int i = startIndex; i < this.networkAdapterRows.Count; i++)
        {
            if (this.networkAdapterRows[i].AdapterId == adapterId)
                return i;
        }
        return -1;
    }

    private void SyncUsers(IReadOnlyList<UserSessionInfo> incoming)
    {
        int? prevSessionId = SelectedUser?.SessionId;
        var activeIds = new HashSet<int>(incoming.Count);
        for (int i = 0; i < incoming.Count; i++)
            activeIds.Add(incoming[i].SessionId);

        for (int i = this.userSessionRows.Count - 1; i >= 0; i--)
        {
            if (!activeIds.Contains(this.userSessionRows[i].SessionId))
                this.userSessionRows.RemoveAt(i);
        }

        for (int targetIdx = 0; targetIdx < incoming.Count; targetIdx++)
        {
            var fresh = incoming[targetIdx];
            int existingIdx = -1;
            for (int i = targetIdx; i < this.userSessionRows.Count; i++)
            {
                if (this.userSessionRows[i].SessionId == fresh.SessionId)
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                if (existingIdx > targetIdx)
                    this.userSessionRows.Move(existingIdx, targetIdx);
                if (!Equals(this.userSessionRows[targetIdx], fresh))
                    this.userSessionRows[targetIdx] = fresh;
            }
            else
            {
                this.userSessionRows.Insert(Math.Min(targetIdx, this.userSessionRows.Count), fresh);
            }
        }

        if (prevSessionId.HasValue)
        {
            var restoredUser = this.userSessionRows.FirstOrDefault(u => u.SessionId == prevSessionId.Value);
            if (!ReferenceEquals(SelectedUser, restoredUser))
                SelectedUser = restoredUser;
        }
    }

    private void ApplyProcessesSnapshot(IReadOnlyList<ProcessSnapshot> processes)
    {
        AllProcesses = processes;

        var alivePids = new HashSet<int>(processes.Count);
        for (int i = 0; i < processes.Count; i++)
            alivePids.Add(processes[i].Pid);

        List<int>? exitedPids = null;
        foreach (int pid in this.processRowsByPid.Keys)
        {
            if (!alivePids.Contains(pid))
            {
                exitedPids ??= [];
                exitedPids.Add(pid);
            }
        }
        if (exitedPids is not null)
        {
            for (int i = 0; i < exitedPids.Count; i++)
                this.processRowsByPid.Remove(exitedPids[i]);
        }

        ApplyProcessFilter();
    }

    private void ApplyProcessFilter()
    {
        int? prevPid = SelectedProcess?.Pid;
        var src = AllProcesses;
        IReadOnlyList<ProcessSnapshot> desired;

        if (UxPlusEnabled && !string.IsNullOrWhiteSpace(ProcessSearchQuery))
        {
            var q = ProcessSearchQuery.Trim();
            desired = src.Where(p =>
                p.DisplayImageName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(q, StringComparison.Ordinal) ||
                p.UserName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.CommandLine.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.HostedServicesSummary.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else
        {
            desired = src;
        }

        var orderedItems = this.showProcessesAsTree
            ? BuildProcessTreeOrder(desired)
            : BuildFlatProcessOrder(desired);

        var desiredPids = new HashSet<int>(orderedItems.Count);
        for (int i = 0; i < orderedItems.Count; i++)
            desiredPids.Add(orderedItems[i].Item.Pid);

        for (int i = this.filteredProcessRows.Count - 1; i >= 0; i--)
        {
            if (!desiredPids.Contains(this.filteredProcessRows[i].Pid))
                this.filteredProcessRows.RemoveAt(i);
        }

        bool metricsChanged = false;
        for (int targetIdx = 0; targetIdx < orderedItems.Count; targetIdx++)
        {
            var entry = orderedItems[targetIdx];
            var fresh = entry.Item;
            if (this.processRowsByPid.TryGetValue(fresh.Pid, out var existing))
            {
                metricsChanged |= existing.GpuUsagePercent != fresh.GpuUsagePercent
                    || existing.CpuUsagePercent != fresh.CpuUsagePercent
                    || existing.NetworkSendBytesPerSecond != fresh.NetworkSendBytesPerSecond
                    || existing.NetworkReceiveBytesPerSecond != fresh.NetworkReceiveBytesPerSecond;
                string previousTreePrefix = fresh.TreePrefix;
                fresh.TreePrefix = entry.Prefix;
                existing.UpdateFrom(fresh);
                fresh.TreePrefix = previousTreePrefix;

                if (targetIdx < this.filteredProcessRows.Count && this.filteredProcessRows[targetIdx].Pid == fresh.Pid)
                    continue;

                int curIdx = FindFilteredProcessIndex(fresh.Pid, targetIdx + 1);
                if (curIdx > targetIdx)
                    this.filteredProcessRows.Move(curIdx, targetIdx);
                else if (curIdx < 0)
                    this.filteredProcessRows.Insert(Math.Min(targetIdx, this.filteredProcessRows.Count), existing);
            }
            else
            {
                var created = fresh.Clone();
                created.TreePrefix = entry.Prefix;
                this.processRowsByPid[fresh.Pid] = created;
                this.filteredProcessRows.Insert(Math.Min(targetIdx, this.filteredProcessRows.Count), created);
            }
        }

        if (metricsChanged)
            ProcessMetricSortKeysChanged?.Invoke();

        if (prevPid.HasValue)
        {
            var restoredProc = this.processRowsByPid.TryGetValue(prevPid.Value, out var row) && desiredPids.Contains(prevPid.Value)
                ? row
                : null;
            if (!ReferenceEquals(SelectedProcess, restoredProc))
                SelectedProcess = restoredProc;
        }
    }

    private readonly record struct OrderedProcessEntry(ProcessSnapshot Item, string Prefix);

    private static List<OrderedProcessEntry> BuildFlatProcessOrder(IReadOnlyList<ProcessSnapshot> items)
    {
        var result = new List<OrderedProcessEntry>(items.Count);
        for (int i = 0; i < items.Count; i++)
            result.Add(new OrderedProcessEntry(items[i], string.Empty));
        return result;
    }

    private static List<OrderedProcessEntry> BuildProcessTreeOrder(IReadOnlyList<ProcessSnapshot> items)
    {
        var result = new List<OrderedProcessEntry>(items.Count);
        if (items.Count == 0)
            return result;

        var byPid = new Dictionary<int, ProcessSnapshot>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var proc = items[i];
            byPid.TryAdd(proc.Pid, proc);
        }

        var childrenByParent = new Dictionary<int, List<ProcessSnapshot>>();
        var roots = new List<ProcessSnapshot>();

        for (int i = 0; i < items.Count; i++)
        {
            var proc = items[i];
            int parentPid = proc.ParentPid;
            bool hasValidParent =
                proc.Pid != 0 &&
                parentPid > 0 &&
                parentPid != proc.Pid &&
                byPid.ContainsKey(parentPid) &&
                !CreatesParentCycle(proc.Pid, parentPid, byPid);

            if (hasValidParent)
            {
                if (!childrenByParent.TryGetValue(parentPid, out var children))
                {
                    children = [];
                    childrenByParent[parentPid] = children;
                }
                children.Add(proc);
            }
            else
            {
                roots.Add(proc);
            }
        }

        var visited = new HashSet<int>(items.Count);

        void Traverse(ProcessSnapshot node, string ancestorGuide, bool isLast, int depth)
        {
            if (!visited.Add(node.Pid))
                return;

            string prefix = depth == 0
                ? string.Empty
                : ancestorGuide + (isLast ? "└─ " : "├─ ");

            result.Add(new OrderedProcessEntry(node, prefix));

            if (childrenByParent.TryGetValue(node.Pid, out var kids))
            {
                string nextGuide = depth == 0
                    ? " "
                    : ancestorGuide + (isLast ? "   " : "│  ");

                for (int k = 0; k < kids.Count; k++)
                    Traverse(kids[k], nextGuide, k == kids.Count - 1, depth + 1);
            }
        }

        for (int r = 0; r < roots.Count; r++)
            Traverse(roots[r], string.Empty, r == roots.Count - 1, 0);

        // Safety fallback for any remaining unvisited nodes
        for (int i = 0; i < items.Count; i++)
        {
            if (!visited.Contains(items[i].Pid))
                Traverse(items[i], string.Empty, true, 0);
        }

        return result;
    }

    private static bool CreatesParentCycle(int startPid, int candidateParentPid, Dictionary<int, ProcessSnapshot> byPid)
    {
        int current = candidateParentPid;
        int maxHops = byPid.Count + 1;
        for (int hop = 0; hop < maxHops; hop++)
        {
            if (current == startPid)
                return true;
            if (current <= 0 || !byPid.TryGetValue(current, out var parentProc))
                return false;
            if (parentProc.ParentPid == current)
                return false;
            current = parentProc.ParentPid;
        }
        return true;
    }

    private int FindFilteredProcessIndex(int pid, int startIndex)
    {
        for (int i = startIndex; i < this.filteredProcessRows.Count; i++)
        {
            if (this.filteredProcessRows[i].Pid == pid)
                return i;
        }
        return -1;
    }

    private void SyncNetworkGraphs(IReadOnlyList<NetworkAdapterSnapshot> adapters)
    {
        var active = adapters.Where(a => a.IsOperational).ToList();
        if (active.Count == 0 && adapters.Count > 0)
            active = adapters.Take(2).ToList();

        // Rebuild graph cards if adapter set changed
        if (AdapterGraphs.Count != active.Count ||
            !AdapterGraphs.Select(g => g.AdapterId).SequenceEqual(active.Select(a => a.AdapterId)))
        {
            AdapterGraphs.Clear();
            foreach (var a in active)
            {
                AdapterGraphs.Add(new NetworkAdapterGraphViewModel(
                    a.AdapterId,
                    $"{a.AdapterName} ({ColumnDefinitions.FormatLinkSpeed(a.LinkSpeedBitsPerSec, Loc)})"));
            }
        }

        for (int i = 0; i < active.Count; i++)
        {
            var a = active[i];
            var g = AdapterGraphs[i];
            g.TotalSeries = a.History.Select(h => h.TotalPercent).ToArray();
            g.SentSeries = a.History.Select(h => h.SentPercent).ToArray();
            g.ReceivedSeries = a.History.Select(h => h.ReceivedPercent).ToArray();
            g.ShowTotal = NetworkShowBytesTotal;
            g.ShowSent = NetworkShowBytesSent;
            g.ShowReceived = NetworkShowBytesReceived;
            g.AutoScale = UxPlusEnabled;
            g.GridOffset = GridScrollOffset;
            g.ScaleBadge = TaskManager.Core.Models.ColumnDefinitions.FormatRatePerSec(a.CurrentBytesPerSecond, Loc);
        }
    }

    private void UpdateStatusBarStrings()
    {
        if (LatestSnapshot is null) return;
        var perf = LatestSnapshot.Performance;
        string freezeSuffix = IsCtrlFreezeActive ? Loc["Status_CtrlFrozen"] : string.Empty;
        StatusProcessesText = string.Format(Loc["Status_Processes"], perf.TotalProcesses) + freezeSuffix;
        StatusCpuText = string.Format(Loc["Status_Cpu"], (int)Math.Round(perf.TotalCpuPercent));
        StatusMemoryText = string.Format(Loc["Status_Mem"], (int)Math.Round(perf.PhysicalMemoryUsedPercent));
    }

    private void UpdateWindowTitle()
    {
        string baseTitle = OperatingSystem.IsWindows() ? Loc["AppTitle"] : $"{Loc["AppTitleCrossPlatform"]} ({Platform.PlatformName})";
        WindowTitle = Platform.Processes.IsElevated ? $"{baseTitle} [Administrator]" : baseTitle;
    }

    // Menu Commands
    [RelayCommand]
    public void SetTheme(string mode)
    {
        IsDarkMode = string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyApplicationThemeVariant(bool dark)
    {
        if (Application.Current is not null)
            Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    [RelayCommand]
    public void SetLanguage(string langCode)
    {
        var newLang = string.Equals(langCode, "en", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.Russian;
        Loc.Language = newLang;
        _settings.Language = newLang;
        UpdateNpu(LatestSnapshot?.Npu);
        UpdateWindowTitle();
        UpdateStatusBarStrings();
        foreach (var appRow in Applications)
            appRow.NotifyLanguageChanged();
        var selectedService = SelectedService;
        foreach (var svcRow in Services)
            svcRow.NotifyLanguageChanged();
        ServiceSortKeysChanged?.Invoke();
        SelectedService = selectedService;
        ProcessColumnsChanged?.Invoke();
        NetworkColumnsChanged?.Invoke();
        UserColumnsChanged?.Invoke();
    }

    [RelayCommand]
    public void SetUpdateSpeed(UpdateSpeed speed) => CurrentUpdateSpeed = speed;

    [RelayCommand]
    public void SetCpuHistoryMode(bool perCore) => CpuHistoryPerCore = perCore;

    [RelayCommand]
    public void ToggleTinyFootprint()
    {
        IsTinyFootprintMode = !IsTinyFootprintMode;
        if (IsTinyFootprintMode)
            NotificationBanner = Loc["TinyFootprint_Hint"];
        else
            NotificationBanner = string.Empty;
    }

    [RelayCommand]
    public void ResetNetworkStats()
    {
        _engine.ResetNetworkCounters();
        _ = RefreshSnapshotAsync();
    }

    [RelayCommand]
    public void ResetFactorySettings()
    {
        if (ExtendedNpuMonitoring && Platform.Npu is IExtendedNpuMonitoring monitoring)
        {
            if (!monitoring.Configure(false)) NotificationBanner = Loc["Npu_Error"];
            _settings.ExtendedNpuMonitoring = false;
            OnPropertyChanged(nameof(ExtendedNpuMonitoring));
        }
        var fresh = _settingsService.ResetToFactoryDefaults();
        Loc.Language = fresh.Language;
        AlwaysOnTop = fresh.AlwaysOnTop;
        MinimizeOnUse = fresh.MinimizeOnUse;
        HideWhenMinimized = fresh.HideWhenMinimized;
        CurrentUpdateSpeed = fresh.UpdateSpeed;
        CpuHistoryPerCore = fresh.CpuHistoryPerCore;
        ShowKernelTimes = fresh.ShowKernelTimes;
        NetworkTabAlwaysActive = fresh.NetworkTabAlwaysActive;
        NetworkShowCumulativeData = fresh.NetworkShowCumulativeData;
        NetworkShowBytesTotal = fresh.NetworkShowBytesTotal;
        NetworkShowBytesSent = fresh.NetworkShowBytesSent;
        NetworkShowBytesReceived = fresh.NetworkShowBytesReceived;
        UxPlusEnabled = fresh.UxPlusEnabled;
        ShowProcessesAsTree = fresh.ShowProcessesAsTree;
        IsDarkMode = fresh.IsDarkMode;
        IconDesign = fresh.IconDesign;
        _settings.VisibleProcessColumns = fresh.VisibleProcessColumns;
        _settings.VisibleNetworkColumns = fresh.VisibleNetworkColumns;
        _settings.VisibleUserColumns = fresh.VisibleUserColumns;
        _settings.WindowWidth = fresh.WindowWidth;
        _settings.WindowHeight = fresh.WindowHeight;
        _settings.WindowX = _settings.WindowY = null;
        _settings.Maximized = _settings.ResourceMonitorOpen = false;
        _settings.ResourceMonitor = fresh.ResourceMonitor;
        _settings.ApplicationsTable = fresh.ApplicationsTable;
        _settings.ProcessesTable = fresh.ProcessesTable;
        _settings.ServicesTable = fresh.ServicesTable;
        _settings.NetworkTable = fresh.NetworkTable;
        _settings.ResourceTable = fresh.ResourceTable;
        SelectedTabIndex = HasApplicationsTab ? 0 : 1;
        IsTinyFootprintMode = false;
        LayoutReset?.Invoke();
        ProcessColumnsChanged?.Invoke();
        NetworkColumnsChanged?.Invoke();
        UserColumnsChanged?.Invoke();
        _ = RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task OpenNewTaskAsync(bool ctrlHeld = false)
    {
        // Classic Windows XP / Windows 7 secret Ctrl+New Task hatch (PDF p. 6)
        if (ctrlHeld)
        {
            var res = Platform.Windows.OpenSystemTerminal();
            if (!res.Success && RequestMessageDialogAsync is not null)
                await RequestMessageDialogAsync(Loc["Menu_File_NewTask"], res.Message);
            return;
        }

        if (RequestNewTaskDialogAsync is not null)
            await RequestNewTaskDialogAsync(false);
    }

    [RelayCommand]
    public async Task OpenSelectColumnsAsync()
    {
        if (!CanSelectColumns || RequestSelectColumnsDialogAsync is null) return;
        await RequestSelectColumnsDialogAsync();
    }

    [RelayCommand]
    public void NotifyColumnsUpdated()
    {
        _settingsService.Save(_settings);
        if (IsProcessesTab) ProcessColumnsChanged?.Invoke();
        else if (IsNetworkingTab) NetworkColumnsChanged?.Invoke();
        else if (IsUsersTab) UserColumnsChanged?.Invoke();
    }

    [RelayCommand]
    public void ExitApplication()
    {
        SaveSettings();
        RequestExitApplication?.Invoke();
    }

    // Tab 1 Commands (Applications)
    [RelayCommand]
    public async Task EndApplicationTaskAsync()
    {
        var app = SelectedApplication;
        if (app is null) return;

        var res = Platform.Windows.EndWindowTask(app.WindowHandle, app.OwnerPid, forceIfHung: false);
        if (!res.Success && RequestConfirmationAsync is not null)
        {
            bool force = await RequestConfirmationAsync(
                Loc["Dlg_ConfirmKill_Title"],
                string.Format(Loc["Dlg_ConfirmKill_Body"], app.TaskTitle, app.OwnerPid));
            if (force)
                Platform.Windows.EndWindowTask(app.WindowHandle, app.OwnerPid, forceIfHung: true);
        }
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public void SwitchToApplication()
    {
        var app = SelectedApplication;
        if (app is null) return;
        Platform.Windows.SwitchToWindow(app.WindowHandle);
        if (MinimizeOnUse)
            RequestMinimizeWindow?.Invoke();
    }

    [RelayCommand]
    public void BringApplicationToFront()
    {
        var app = SelectedApplication;
        if (app is null) return;
        Platform.Windows.BringToFront(app.WindowHandle);
    }

    [RelayCommand]
    public void ArrangeWindows(WindowArrangeMode mode)
    {
        var handles = SelectedApplication is not null
            ? new[] { SelectedApplication.WindowHandle }
            : Applications.Select(a => a.WindowHandle).ToArray();
        if (handles.Length > 0)
            Platform.Windows.ArrangeWindows(handles, mode);
    }

    [RelayCommand]
    public void GoToApplicationProcess()
    {
        var app = SelectedApplication;
        if (app is null) return;
        ShowAllUsersProcesses = true;
        SelectedTabIndex = 1;
        SelectedProcess = FilteredProcesses.FirstOrDefault(p => p.Pid == app.OwnerPid);
    }

    // Tab 2 Commands (Processes - all 9 context menu actions + UX+)
    [RelayCommand]
    public async Task ToggleAllUsersOrElevateAsync()
    {
        ShowAllUsersProcesses = !ShowAllUsersProcesses;
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task OpenProcessFileLocationAsync()
    {
        var p = SelectedProcess;
        if (p is null) return;
        var res = Platform.Processes.OpenFileLocation(p.ImagePathName);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Proc_Ctx_OpenFileLocation"], res.Message);
    }

    [RelayCommand]
    public async Task EndSelectedProcessAsync() => await TerminateProcessInternalAsync(killTree: false);

    [RelayCommand]
    public async Task EndSelectedProcessTreeAsync() => await TerminateProcessInternalAsync(killTree: true);

    private async Task TerminateProcessInternalAsync(bool killTree)
    {
        var p = SelectedProcess;
        if (p is null) return;

        if (p.IsCriticalSystemProcess || p.IsSystemIdle)
        {
            if (RequestMessageDialogAsync is not null)
            {
                await RequestMessageDialogAsync(
                    Loc["Dlg_CriticalBlock_Title"],
                    string.Format(Loc["Dlg_CriticalBlock_Body"], p.DisplayImageName));
            }
            return;
        }

        if (RequestConfirmationAsync is not null)
        {
            bool confirmed = await RequestConfirmationAsync(
                Loc["Dlg_ConfirmKill_Title"],
                string.Format(Loc["Dlg_ConfirmKill_Body"], p.DisplayImageName, p.Pid));
            if (!confirmed) return;
        }

        var res = Platform.Processes.TerminateProcess(p.Pid, killTree);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Proc_EndProcess"], res.Message);

        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task SetProcessPriorityAsync(ProcessPriorityLevel level)
    {
        var p = SelectedProcess;
        if (p is null) return;
        var res = Platform.Processes.SetPriority(p.Pid, level);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Proc_Ctx_SetPriority"], res.Message);
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task OpenSetAffinityAsync()
    {
        var p = SelectedProcess;
        if (p is null || RequestSetAffinityDialogAsync is null) return;
        await RequestSetAffinityDialogAsync(p);
    }

    [RelayCommand]
    public async Task CreateProcessDumpAsync()
    {
        var p = SelectedProcess;
        if (p is null) return;
        var res = await Task.Run(() => Platform.Processes.CreateDumpFile(p.Pid, p.ImageName));
        if (RequestMessageDialogAsync is not null)
        {
            string title = Loc["Proc_Ctx_CreateDump"];
            string body = res.Success
                ? $"Файл дампа успешно сохранён:\n{res.Message}"
                : res.Message;
            await RequestMessageDialogAsync(title, body);
        }
    }

    [RelayCommand]
    public async Task ToggleProcessUacVirtualizationAsync()
    {
        var p = SelectedProcess;
        if (p is null) return;
        bool next = p.UacVirtualization != UacVirtualizationState.Enabled;
        var res = Platform.Processes.SetUacVirtualization(p.Pid, next);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Proc_Ctx_UacVirtualization"], res.Message);
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task OpenProcessPropertiesAsync()
    {
        var p = SelectedProcess;
        if (p is null) return;
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(p.ImagePathName))
            Platform.Processes.OpenFileProperties(p.ImagePathName);
        if (RequestProcessPropertiesDialogAsync is not null)
            await RequestProcessPropertiesDialogAsync(p);
    }

    [RelayCommand]
    public void GoToProcessServices()
    {
        var p = SelectedProcess;
        if (p is null) return;
        _highlightedServicePid = p.Pid;
        SelectedTabIndex = 2;
        foreach (var s in Services)
            s.IsHighlighted = s.Pid == p.Pid;
        SelectedService = Services.FirstOrDefault(s => s.Pid == p.Pid);
    }

    [RelayCommand]
    public void SearchProcessOnline()
    {
        var p = SelectedProcess;
        if (p is null) return;
        string url = $"https://www.google.com/search?q={Uri.EscapeDataString(p.ImageName + " process")}";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    // Tab 3 Commands (Services)
    [RelayCommand]
    public async Task StartSelectedServiceAsync()
    {
        var s = SelectedService;
        if (s is null) return;
        var res = await Task.Run(() => Platform.Services.StartService(s.Name));
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Svc_Ctx_Start"], res.Message);
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public async Task StopSelectedServiceAsync()
    {
        var s = SelectedService;
        if (s is null) return;
        var res = await Task.Run(() => Platform.Services.StopService(s.Name));
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["Svc_Ctx_Stop"], res.Message);
        await RefreshSnapshotAsync(true);
    }

    [RelayCommand]
    public void GoToServiceProcess()
    {
        var s = SelectedService;
        if (s?.Pid is null) return;
        ShowAllUsersProcesses = true;
        SelectedTabIndex = 1;
        SelectedProcess = FilteredProcesses.FirstOrDefault(p => p.Pid == s.Pid.Value);
    }

    [RelayCommand]
    public void OpenNativeServices() => Platform.Services.OpenNativeServicesManager();

    // Tab 4 Commands (Performance)
    [RelayCommand]
    public async Task OpenResourceMonitorAsync()
    {
        if (RequestResourceMonitorWindowAsync is not null)
            await RequestResourceMonitorWindowAsync();
    }

    // Tab 6 Commands (Users)
    [RelayCommand]
    public async Task DisconnectUserAsync()
    {
        var u = SelectedUser;
        if (u is null) return;
        var res = Platform.Users.DisconnectSession(u.SessionId);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["User_Btn_Disconnect"], res.Message);
    }

    [RelayCommand]
    public async Task LogoffUserAsync()
    {
        var u = SelectedUser;
        if (u is null) return;
        if (RequestConfirmationAsync is not null)
        {
            bool ok = await RequestConfirmationAsync(Loc["User_Btn_Logoff"], $"{Loc["User_Btn_Logoff"]}: {u.UserName} (ID {u.SessionId})?");
            if (!ok) return;
        }
        var res = Platform.Users.LogoffSession(u.SessionId);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["User_Btn_Logoff"], res.Message);
    }

    [RelayCommand]
    public async Task SendUserMessageAsync()
    {
        var u = SelectedUser;
        if (u is null || RequestSendMessageDialogAsync is null) return;
        await RequestSendMessageDialogAsync(u);
    }

    [RelayCommand]
    public async Task ConnectUserAsync()
    {
        var u = SelectedUser;
        if (u is null) return;
        var res = Platform.Users.ConnectSession(u.SessionId);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["User_Ctx_Connect"], res.Message);
    }

    [RelayCommand]
    public async Task RemoteControlUserAsync()
    {
        var u = SelectedUser;
        if (u is null) return;
        var res = Platform.Users.RemoteControlSession(u.SessionId);
        if (!res.Success && RequestMessageDialogAsync is not null)
            await RequestMessageDialogAsync(Loc["User_Ctx_RemoteControl"], res.Message);
    }

    [RelayCommand]
    public async Task OpenHelpTopicsAsync()
    {
        if (RequestHelpOrAboutDialogAsync is not null)
            await RequestHelpOrAboutDialogAsync(false);
    }

    [RelayCommand]
    public async Task OpenAboutDialogAsync()
    {
        if (RequestHelpOrAboutDialogAsync is not null)
            await RequestHelpOrAboutDialogAsync(true);
    }

    public void ScheduleSave()
    {
        if (_disposed) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveSettings()
    {
        _saveTimer.Stop();
        _settingsService.Save(_settings);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        SaveSettings();
    }
}
