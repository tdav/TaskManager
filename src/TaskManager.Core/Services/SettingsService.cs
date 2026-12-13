using System.Text.Json;
using System.Text.Json.Serialization;
using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public class WindowPlacement
{
    public double WindowWidth { get; set; } = 760;
    public double WindowHeight { get; set; } = 600;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool Maximized { get; set; }
}

public sealed class TableLayout
{
    public List<string> Order { get; set; } = [];
    public Dictionary<string, double> Widths { get; set; } = [];
    public string? SortColumn { get; set; }
    public bool Descending { get; set; }
}

public sealed class TaskManagerSettings : WindowPlacement
{
    internal const int CurrentSchemaVersion = 5;
    public AppLanguage Language { get; set; } = AppLanguage.Russian;
    public UpdateSpeed UpdateSpeed { get; set; } = UpdateSpeed.Normal;

    public bool AlwaysOnTop { get; set; } = false;
    public bool MinimizeOnUse { get; set; } = true; // Active by default in Windows 7 (PDF p. 7)
    public bool HideWhenMinimized { get; set; } = false;
    public bool Show16BitTasks { get; set; } = true;
    public bool ShowAllUsersProcesses { get; set; } = false;
    public bool ShowProcessesAsTree { get; set; } = false;
    public bool IsDarkMode { get; set; } = false;
    [JsonConverter(typeof(IconDesignConverter))]
    public IconDesign IconDesign { get; set; } = IconDesign.Pulse;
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
    public bool ExtendedNpuMonitoring { get; set; }
    public bool TinyFootprint { get; set; }
    public bool ResourceMonitorOpen { get; set; }
    public WindowPlacement ResourceMonitor { get; set; } = new() { WindowWidth = 740, WindowHeight = 520 };
    public TableLayout ApplicationsTable { get; set; } = new();
    public TableLayout ProcessesTable { get; set; } = new();
    public TableLayout ServicesTable { get; set; } = new();
    public TableLayout NetworkTable { get; set; } = new();
    public TableLayout ResourceTable { get; set; } = new();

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
        ResourceMonitor ??= new() { WindowWidth = 740, WindowHeight = 520 };
        ApplicationsTable ??= new();
        ProcessesTable ??= new();
        ServicesTable ??= new();
        NetworkTable ??= new();
        ResourceTable ??= new();
        foreach (var table in new[] { ApplicationsTable, ProcessesTable, ServicesTable, NetworkTable, ResourceTable })
        {
            table.Order ??= [];
            table.Widths ??= [];
        }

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

        if (SchemaVersion < 3)
        {
            VisibleProcessColumns.RemoveAll(column => column is ProcessColumnId.NetworkSend or ProcessColumnId.NetworkReceive);
            int anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.PrivateWorkingSet);
            if (anchor < 0)
                anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.CpuUsage);

            int index = anchor < 0 ? VisibleProcessColumns.Count : anchor + 1;
            VisibleProcessColumns.InsertRange(index,
                [ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive]);
        }

        if (SchemaVersion < 4)
        {
            ProcessColumnId[] oldDefaults =
            [
                ProcessColumnId.ImageName, ProcessColumnId.UserName, ProcessColumnId.CpuUsage,
                ProcessColumnId.PrivateWorkingSet, ProcessColumnId.NetworkSend, ProcessColumnId.NetworkReceive,
                ProcessColumnId.CommandLine, ProcessColumnId.Description
            ];
            if (VisibleProcessColumns.SequenceEqual(oldDefaults))
                VisibleProcessColumns = CreateDefaultProcessColumns();
            else
            {
                VisibleProcessColumns.RemoveAll(id => id is ProcessColumnId.GpuUsage or ProcessColumnId.NpuUsage);
                int anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.CpuUsage);
                if (anchor < 0) anchor = VisibleProcessColumns.IndexOf(ProcessColumnId.ImageName);
                VisibleProcessColumns.Insert(anchor + 1, ProcessColumnId.GpuUsage);
            }
        }

        // Keep the enum value readable so old JSON never resets unrelated preferences.
        const string legacy = nameof(ProcessColumnId.NpuUsage);
        VisibleProcessColumns.RemoveAll(id => id == ProcessColumnId.NpuUsage);
        ProcessesTable.Order.RemoveAll(id => id == legacy);
        ProcessesTable.Widths.Remove(legacy);
        if (ProcessesTable.SortColumn == legacy)
        {
            ProcessesTable.SortColumn = null;
            ProcessesTable.Descending = false;
        }
        SchemaVersion = Math.Max(SchemaVersion, CurrentSchemaVersion);

        WindowWidth = Math.Max(WindowWidth, 320);
        WindowHeight = Math.Max(WindowHeight, 240);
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
            string temporary = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, json);
                File.Move(temporary, _settingsPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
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

// A design introduced by a newer build must not discard the user's other settings.
internal sealed class IconDesignConverter : JsonConverter<IconDesign>
{
    public override IconDesign Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            Enum.TryParse<IconDesign>(reader.GetString(), ignoreCase: true, out var design) &&
            Enum.IsDefined(design))
            return design;

        reader.Skip();
        return IconDesign.Pulse;
    }

    public override void Write(Utf8JsonWriter writer, IconDesign value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(TaskManagerSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;
