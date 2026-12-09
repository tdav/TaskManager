using CommunityToolkit.Mvvm.ComponentModel;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;

namespace TaskManager.App.ViewModels;

public sealed partial class ApplicationRowViewModel : ObservableObject
{
    private string taskTitle;
    private AppWindowStatus rawStatus;
    private int ownerPid;
    private string processName;

    public nint WindowHandle { get; }

    public string TaskTitle
    {
        get => this.taskTitle;
        private set => SetProperty(ref this.taskTitle, value);
    }

    public AppWindowStatus RawStatus
    {
        get => this.rawStatus;
        private set
        {
            if (SetProperty(ref this.rawStatus, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(IsNotResponding));
            }
        }
    }

    public int OwnerPid
    {
        get => this.ownerPid;
        private set => SetProperty(ref this.ownerPid, value);
    }

    public string ProcessName
    {
        get => this.processName;
        private set => SetProperty(ref this.processName, value);
    }

    public string StatusText => RawStatus == AppWindowStatus.NotResponding
        ? Localizer.Instance["App_Status_NotResponding"]
        : Localizer.Instance["App_Status_Running"];

    public bool IsNotResponding => RawStatus == AppWindowStatus.NotResponding;

    public ApplicationRowViewModel(AppWindowInfo info)
    {
        WindowHandle = info.WindowHandle;
        this.taskTitle = info.TaskTitle;
        this.rawStatus = info.Status;
        this.ownerPid = info.OwnerPid;
        this.processName = info.ProcessName;
    }

    public void UpdateFrom(AppWindowInfo info)
    {
        TaskTitle = info.TaskTitle;
        RawStatus = info.Status;
        OwnerPid = info.OwnerPid;
        ProcessName = info.ProcessName;
    }

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(StatusText));
}

public sealed partial class ServiceRowViewModel : ObservableObject
{
    private int? pid;
    private string description;
    private ServiceRunStatus rawStatus;
    private string groupName;
    private bool isDisabled;
    private bool isHighlighted;

    public string Name { get; }

    public int? Pid
    {
        get => this.pid;
        private set
        {
            if (SetProperty(ref this.pid, value))
                OnPropertyChanged(nameof(PidText));
        }
    }

    public string PidText => Pid.HasValue ? Pid.Value.ToString() : string.Empty;

    public string Description
    {
        get => this.description;
        private set => SetProperty(ref this.description, value);
    }

    public ServiceRunStatus RawStatus
    {
        get => this.rawStatus;
        private set
        {
            if (SetProperty(ref this.rawStatus, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
            }
        }
    }

    public string Group
    {
        get => this.groupName;
        private set => SetProperty(ref this.groupName, value);
    }

    public bool IsDisabled
    {
        get => this.isDisabled;
        private set
        {
            if (SetProperty(ref this.isDisabled, value))
                OnPropertyChanged(nameof(CanStart));
        }
    }

    public bool IsHighlighted
    {
        get => this.isHighlighted;
        set => SetProperty(ref this.isHighlighted, value);
    }

    public string StatusText
    {
        get
        {
            var loc = Localizer.Instance;
            return RawStatus switch
            {
                ServiceRunStatus.Running => loc["Svc_Status_Running"],
                ServiceRunStatus.Stopped => loc["Svc_Status_Stopped"],
                ServiceRunStatus.Paused => loc["Svc_Status_Paused"],
                _ => loc["Svc_Status_Pending"]
            };
        }
    }

    public bool CanStart => RawStatus == ServiceRunStatus.Stopped && !IsDisabled;
    public bool CanStop => RawStatus == ServiceRunStatus.Running;

    public ServiceRowViewModel(ServiceInfo info, bool highlighted = false)
    {
        Name = info.Name;
        this.pid = info.Pid;
        this.description = info.Description;
        this.rawStatus = info.Status;
        this.groupName = info.Group;
        this.isDisabled = info.IsDisabled;
        this.isHighlighted = highlighted;
    }

    public void UpdateFrom(ServiceInfo info, bool highlighted)
    {
        Pid = info.Pid;
        Description = info.Description;
        RawStatus = info.Status;
        Group = info.Group;
        IsDisabled = info.IsDisabled;
        IsHighlighted = highlighted;
    }

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(StatusText));
}

public sealed partial class CoreGraphItemViewModel : ObservableObject
{
    public int CoreNumber { get; }
    public string Label { get; }

    [ObservableProperty]
    private IReadOnlyList<double> _totalHistory = [];

    [ObservableProperty]
    private IReadOnlyList<double> _kernelHistory = [];

    [ObservableProperty]
    private bool _showKernelTimes;

    [ObservableProperty]
    private int _gridOffset;

    public CoreGraphItemViewModel(int coreNumber, string label)
    {
        CoreNumber = coreNumber;
        Label = label;
    }
}

public sealed partial class NetworkAdapterGraphViewModel : ObservableObject
{
    public string AdapterId { get; }
    public string HeaderTitle { get; }

    [ObservableProperty]
    private IReadOnlyList<double> _totalSeries = [];

    [ObservableProperty]
    private IReadOnlyList<double> _sentSeries = [];

    [ObservableProperty]
    private IReadOnlyList<double> _receivedSeries = [];

    [ObservableProperty]
    private bool _showTotal = true;

    [ObservableProperty]
    private bool _showSent;

    [ObservableProperty]
    private bool _showReceived;

    [ObservableProperty]
    private bool _autoScale;

    [ObservableProperty]
    private string _scaleBadge = string.Empty;

    [ObservableProperty]
    private int _gridOffset;

    public NetworkAdapterGraphViewModel(string adapterId, string headerTitle)
    {
        AdapterId = adapterId;
        HeaderTitle = headerTitle;
    }
}

public sealed partial class SelectableColumnOption<TId> : ObservableObject where TId : struct, Enum
{
    public TId Id { get; }
    public string Title { get; }
    public bool IsPinned { get; }
    public bool CanToggle => !IsPinned;

    [ObservableProperty]
    private bool _isSelected;

    public SelectableColumnOption(TId id, string title, bool isPinned, bool isSelected)
    {
        Id = id;
        Title = title;
        IsPinned = isPinned;
        _isSelected = isPinned || isSelected;
    }
}

public sealed partial class CpuCoreAffinityOption : ObservableObject
{
    public int CoreIndex { get; }
    public string Label => $"ЦП {CoreIndex}";

    [ObservableProperty]
    private bool _isChecked;

    public CpuCoreAffinityOption(int coreIndex, bool isChecked)
    {
        CoreIndex = coreIndex;
        _isChecked = isChecked;
    }
}
