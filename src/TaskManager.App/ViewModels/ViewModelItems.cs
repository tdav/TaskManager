using CommunityToolkit.Mvvm.ComponentModel;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;

namespace TaskManager.App.ViewModels;

public sealed partial class ApplicationRowViewModel : ObservableObject
{
    public nint WindowHandle { get; }
    public string TaskTitle { get; }
    public AppWindowStatus RawStatus { get; }
    public int OwnerPid { get; }
    public string ProcessName { get; }

    public string StatusText => RawStatus == AppWindowStatus.NotResponding
        ? Localizer.Instance["App_Status_NotResponding"]
        : Localizer.Instance["App_Status_Running"];

    public bool IsNotResponding => RawStatus == AppWindowStatus.NotResponding;

    public ApplicationRowViewModel(AppWindowInfo info)
    {
        WindowHandle = info.WindowHandle;
        TaskTitle = info.TaskTitle;
        RawStatus = info.Status;
        OwnerPid = info.OwnerPid;
        ProcessName = info.ProcessName;
    }
}

public sealed partial class ServiceRowViewModel : ObservableObject
{
    public string Name { get; }
    public int? Pid { get; }
    public string PidText => Pid.HasValue ? Pid.Value.ToString() : string.Empty;
    public string Description { get; }
    public ServiceRunStatus RawStatus { get; }
    public string Group { get; }
    public bool IsDisabled { get; }

    [ObservableProperty]
    private bool _isHighlighted;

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
        Pid = info.Pid;
        Description = info.Description;
        RawStatus = info.Status;
        Group = info.Group;
        IsDisabled = info.IsDisabled;
        _isHighlighted = highlighted;
    }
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
