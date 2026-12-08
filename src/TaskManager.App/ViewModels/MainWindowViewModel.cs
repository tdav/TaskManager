using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;
using TaskManager.Core.Services;

namespace TaskManager.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly MonitoringEngine _engine;
    private readonly SettingsService _settingsService;
    private readonly TaskManagerSettings _settings;
    private readonly DispatcherTimer _timer;
    private int _isPolling;
    private bool _disposed;

    public Localizer Loc => Localizer.Instance;
    public MonitoringEngine Engine => _engine;
    public IPlatformMonitorSuite Platform => _engine.Platform;
    public TaskManagerSettings Settings => _settings;

    // Events for View interactions (dialogs, notifications, DataGrid column rebuilds, minimize on use, tray updates)
    public event Action? ProcessColumnsChanged;
    public event Action? NetworkColumnsChanged;
    public event Action? UserColumnsChanged;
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
    [NotifyPropertyChangedFor(nameof(IsNormalChromeVisible))]
    private bool _isTinyFootprintMode;

    public bool IsNormalChromeVisible => !IsTinyFootprintMode;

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
    public bool IsUsersTab => SelectedTabIndex == 5;
    public bool CanSelectColumns => IsProcessesTab || IsNetworkingTab || IsUsersTab;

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
    public ObservableCollection<ApplicationRowViewModel> Applications { get; } = [];

    [ObservableProperty]
    private ApplicationRowViewModel? _selectedApplication;

    // Tab 2: Processes
    [ObservableProperty]
    private IReadOnlyList<ProcessSnapshot> _allProcesses = [];

    [ObservableProperty]
    private IReadOnlyList<ProcessSnapshot> _filteredProcesses = [];

    [ObservableProperty]
    private ProcessSnapshot? _selectedProcess;

    [ObservableProperty]
    private bool _showAllUsersProcesses;

    [ObservableProperty]
    private string _processSearchQuery = string.Empty;

    // Tab 3: Services
    public ObservableCollection<ServiceRowViewModel> Services { get; } = [];

    [ObservableProperty]
    private ServiceRowViewModel? _selectedService;

    private int? _highlightedServicePid;

    // Tab 4: Performance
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
    public ObservableCollection<NetworkAdapterGraphViewModel> AdapterGraphs { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<NetworkAdapterSnapshot> _networkAdapters = [];

    [ObservableProperty]
    private NetworkAdapterSnapshot? _selectedNetworkAdapter;

    // Tab 6: Users
    [ObservableProperty]
    private IReadOnlyList<UserSessionInfo> _users = [];

    [ObservableProperty]
    private UserSessionInfo? _selectedUser;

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
        _selectedTabIndex = _settings.LastSelectedTabIndex;
        _alwaysOnTop = _settings.AlwaysOnTop;
        _minimizeOnUse = _settings.MinimizeOnUse;
        _hideWhenMinimized = _settings.HideWhenMinimized;
        _show16BitTasks = _settings.Show16BitTasks;
        _uxPlusEnabled = _settings.UxPlusEnabled;
        _currentUpdateSpeed = _settings.UpdateSpeed;
        _cpuHistoryPerCore = _settings.CpuHistoryPerCore;
        _showKernelTimes = _settings.ShowKernelTimes;
        _networkTabAlwaysActive = _settings.NetworkTabAlwaysActive;
        _networkShowCumulativeData = _settings.NetworkShowCumulativeData;
        _networkShowBytesTotal = _settings.NetworkShowBytesTotal;
        _networkShowBytesSent = _settings.NetworkShowBytesSent;
        _networkShowBytesReceived = _settings.NetworkShowBytesReceived;
        _showAllUsersProcesses = _settings.ShowAllUsersProcesses || Platform.Processes.IsElevated;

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
        if (value == 4)
            _engine.ActivateNetworkTab();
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
        if (!value && LatestSnapshot is not null)
        {
            // Unfreezing immediately applies latest buffered processes
            ApplyProcessesSnapshot(LatestSnapshot.Processes);
        }
        UpdateStatusBarStrings();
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

            var snap = await Task.Run(() => _engine.Poll(allUsers, netAlways, netCum, netOpen));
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
        GridScrollOffset = (GridScrollOffset + 3) % 12;

        // 1. Performance & Status Bar ALWAYS update even if Ctrl is held on Processes table (PDF p. 10)
        var perf = snap.Performance;
        CpuUsagePercent = perf.TotalCpuPercent;
        KernelUsagePercent = perf.KernelCpuPercent;
        CpuMeterText = $"{(int)Math.Round(perf.TotalCpuPercent)}%";
        CpuTotalHistory = snap.CpuTotalHistory;
        CpuKernelHistory = snap.CpuKernelHistory;

        while (PerCoreGraphs.Count < snap.PerCoreTotalHistory.Count)
        {
            int idx = PerCoreGraphs.Count;
            PerCoreGraphs.Add(new CoreGraphItemViewModel(idx, $"ЦП {idx}"));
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

        // 2. Applications
        nint? prevAppHwnd = SelectedApplication?.WindowHandle;
        Applications.Clear();
        ApplicationRowViewModel? restoredApp = null;
        foreach (var a in snap.Applications)
        {
            var vm = new ApplicationRowViewModel(a);
            Applications.Add(vm);
            if (prevAppHwnd.HasValue && a.WindowHandle == prevAppHwnd.Value)
                restoredApp = vm;
        }
        if (restoredApp is not null)
            SelectedApplication = restoredApp;

        // 3. Processes (frozen while holding Ctrl unless forced by F5 / Refresh Now)
        if (!IsCtrlFreezeActive || forceEvenIfFrozen)
        {
            ApplyProcessesSnapshot(snap.Processes);
        }

        // 4. Services
        string? prevSvcName = SelectedService?.Name;
        Services.Clear();
        ServiceRowViewModel? restoredSvc = null;
        foreach (var s in snap.Services)
        {
            bool hl = _highlightedServicePid.HasValue && s.Pid == _highlightedServicePid.Value;
            var vm = new ServiceRowViewModel(s, hl);
            Services.Add(vm);
            if (prevSvcName is not null && string.Equals(s.Name, prevSvcName, StringComparison.OrdinalIgnoreCase))
                restoredSvc = vm;
            else if (restoredSvc is null && hl)
                restoredSvc = vm;
        }
        if (restoredSvc is not null)
            SelectedService = restoredSvc;

        // 5. Networking
        string? prevNetId = SelectedNetworkAdapter?.AdapterId;
        NetworkAdapters = snap.NetworkAdapters;
        if (prevNetId is not null)
            SelectedNetworkAdapter = snap.NetworkAdapters.FirstOrDefault(n => n.AdapterId == prevNetId);

        SyncNetworkGraphs(snap.NetworkAdapters);

        // 6. Users
        int? prevSessionId = SelectedUser?.SessionId;
        Users = snap.Users;
        if (prevSessionId.HasValue)
            SelectedUser = snap.Users.FirstOrDefault(u => u.SessionId == prevSessionId.Value);

        TickUpdated?.Invoke(snap);
    }

    private void ApplyProcessesSnapshot(IReadOnlyList<ProcessSnapshot> processes)
    {
        AllProcesses = processes;
        ApplyProcessFilter();
    }

    private void ApplyProcessFilter()
    {
        int? prevPid = SelectedProcess?.Pid;
        var src = AllProcesses;

        if (UxPlusEnabled && !string.IsNullOrWhiteSpace(ProcessSearchQuery))
        {
            var q = ProcessSearchQuery.Trim();
            FilteredProcesses = src.Where(p =>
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
            FilteredProcesses = src;
        }

        if (prevPid.HasValue)
            SelectedProcess = FilteredProcesses.FirstOrDefault(p => p.Pid == prevPid.Value);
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
            g.ScaleBadge = FormatRatePerSec(a.CurrentBytesPerSecond);
        }
    }

    private string FormatRatePerSec(long bytesPerSec)
    {
        bool ru = Loc.Language == AppLanguage.Russian;
        if (bytesPerSec >= 1024 * 1024)
            return $"{bytesPerSec / (1024.0 * 1024.0):0.00} {(ru ? "МБ/с" : "MB/s")}";
        if (bytesPerSec >= 1024)
            return $"{bytesPerSec / 1024.0:0.0} {(ru ? "КБ/с" : "KB/s")}";
        return $"{bytesPerSec} {(ru ? "Б/с" : "B/s")}";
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
    public void SetLanguage(string langCode)
    {
        var newLang = string.Equals(langCode, "en", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.Russian;
        Loc.Language = newLang;
        _settings.Language = newLang;
        UpdateWindowTitle();
        UpdateStatusBarStrings();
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
        _settings.VisibleProcessColumns = fresh.VisibleProcessColumns;
        _settings.VisibleNetworkColumns = fresh.VisibleNetworkColumns;
        _settings.VisibleUserColumns = fresh.VisibleUserColumns;
        IsTinyFootprintMode = false;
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

    public void SaveSettings() => _settingsService.Save(_settings);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        SaveSettings();
    }
}
