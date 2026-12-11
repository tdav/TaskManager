using System.Text.Json;
using System.Text.Json.Serialization;
using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class TaskManagerSettings
{
    internal const int CurrentSchemaVersion = 3;
    public AppLanguage Language { get; set; } = AppLanguage.Russian;
    public UpdateSpeed UpdateSpeed { get; set; } = UpdateSpeed.Normal;

    public bool AlwaysOnTop { get; set; } = false;
    public bool MinimizeOnUse { get; set; } = true; // Active by default in Windows 7 (PDF p. 7)
    public bool HideWhenMinimized { get; set; } = false;
    public bool Show16BitTasks { get; set; } = true;
    public bool ShowAllUsersProcesses { get; set; } = false;
    public bool ShowProcessesAsTree { get; set; } = false;
    public bool IsDarkMode { get; set; } = false;
    public int SchemaVersion { get; set; } = 0;

    public bool CpuHistoryPerCore { get; set; } = true;
    public bool ShowKernelTimes { get; set; } = false;

    public bool NetworkTabAlwaysActive { get; set; } = false;
    public bool NetworkShowCumulativeData { get; set; } = false;
    public bool NetworkShowBytesTotal { get; set; } = true;
    public bool NetworkShowBytesSent { get; set; } = false;
    public bool NetworkShowBytesReceived { get; set; } = false;

    /// <summary>
    /// Optional diagnostic enhancements addressing the 7 UX issues from PDF Section 8.
    /// </summary>
    public bool UxPlusEnabled { get; set; } = true;

    public int LastSelectedTabIndex { get; set; } = 0; // Applications tab opens by default in Win7 (PDF p. 10)
    public double WindowWidth { get; set; } = 760;
    public double WindowHeight { get; set; } = 600;

    public List<ProcessColumnId> VisibleProcessColumns { get; set; } = CreateDefaultProcessColumns();
    public List<NetworkColumnId> VisibleNetworkColumns { get; set; } = CreateDefaultNetworkColumns();
    public List<UserColumnId> VisibleUserColumns { get; set; } = CreateDefaultUserColumns();

    public static List<ProcessColumnId> CreateDefaultProcessColumns()
        => ColumnDefinitions.ProcessColumns
            .Where(c => c.DefaultVisible)
            .Select(c => c.Id)
            .ToList();

    public static List<NetworkColumnId> CreateDefaultNetworkColumns()
        => ColumnDefinitions.NetworkColumns
            .Where(c => c.DefaultVisible)
            .Select(c => c.Id)
            .ToList();

    public static List<UserColumnId> CreateDefaultUserColumns()
        => ColumnDefinitions.UserColumns
            .Where(c => c.DefaultVisible)
            .Select(c => c.Id)
            .ToList();

    public void Normalize()
    {
        if (!VisibleProcessColumns.Contains(ProcessColumnId.ImageName))
            VisibleProcessColumns.Insert(0, ProcessColumnId.ImageName);
        if (!VisibleNetworkColumns.Contains(NetworkColumnId.AdapterName))
            VisibleNetworkColumns.Insert(0, NetworkColumnId.AdapterName);
        if (!VisibleUserColumns.Contains(UserColumnId.UserName))
            VisibleUserColumns.Insert(0, UserColumnId.UserName);

        if (SchemaVersion < 2)
        {
            if (!VisibleProcessColumns.Contains(ProcessColumnId.CommandLine))
                VisibleProcessColumns.Add(ProcessColumnId.CommandLine);
            SchemaVersion = 2;
        }

        if (SchemaVersion < CurrentSchemaVersion)
        {
            VisibleProcessColumns.RemoveAll(column => column is ProcessColumnId.NetworkSend or ProcessColumnId.NetworkReceive);
            int anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.PrivateWorkingSet);
            if (anchor < 0)
                anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.CpuUsage);

            int index = anchor < 0 ? VisibleProcessColumns.Count : anchor + 1;
            VisibleProcessColumns.InsertRange(index,
                [ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive]);
            SchemaVersion = CurrentSchemaVersion;
        }

        WindowWidth = Math.Clamp(WindowWidth, 420, 3840);
        WindowHeight = Math.Clamp(WindowHeight, 360, 2160);
        LastSelectedTabIndex = Math.Clamp(LastSelectedTabIndex, 0, 4);
    }
}

public sealed class SettingsService
{
    private readonly string _settingsPath;

    public SettingsService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsPath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
                appData = Path.GetTempPath();
            var dir = Path.Combine(appData, "Win7TaskManagerAvalonia");
            _settingsPath = Path.Combine(dir, "settings.json");
        }
    }

    public string SettingsPath => _settingsPath;

    public TaskManagerSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.TaskManagerSettings);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupted config falls back cleanly to factory defaults ("fail and bail" immunity)
        }

        var def = new TaskManagerSettings { SchemaVersion = TaskManagerSettings.CurrentSchemaVersion };
        return def;
    }

    public void Save(TaskManagerSettings settings)
    {
        try
        {
            settings.Normalize();
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.TaskManagerSettings);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore read-only filesystem errors on exit
        }
    }

    public TaskManagerSettings ResetToFactoryDefaults()
    {
        try
        {
            if (File.Exists(_settingsPath))
                File.Delete(_settingsPath);
        }
        catch
        {
            // Ignore deletion error
        }

        var fresh = new TaskManagerSettings { SchemaVersion = TaskManagerSettings.CurrentSchemaVersion };
        Save(fresh);
        return fresh;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(TaskManagerSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;
