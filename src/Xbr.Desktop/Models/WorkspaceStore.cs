using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Media.Imaging;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public sealed record TerminalBookmark(int Transport, string BindPort, string BufferSize, int Flow, bool UntilEmpty, int SerialKind,
    SerialSettings? Com, string Tx, string Rx, string Ending, string Interval);
public sealed record ReceiverBookmark(bool Udp, string RemoteIp, string RemotePort, string SerialPort,
    double ScaleLimit, bool IncludeTime);
public sealed record IecBookmark(string Station, string ServerStation, string PointCount, int Kind);
public sealed record SeriesStyle(bool Plot, string Color, bool Dashed);

public sealed record TrendSettings(string Title, bool Smooth, double Width, string Minutes);
public sealed record BatchSettings(string Address, string Count, string Display, string LineCount, bool Reverse, bool Parse,
    BatchParseDefinition[] Layout);

public sealed record SecsBookmark(ushort DeviceId, ushort ServerId, int Encoding, int ServerEncoding, bool InitializeSelect,
    bool AutoBack, uint? MaxSessions, SecsTemplate[]? Hosts, SecsTemplate[]? Equipment, bool Practice, int Tab);

public sealed record OpenBookmark(string ConnectRevision, bool AutomaticAck, bool KeepAlive, string Extra,
    OpenRequest Read, OpenRequest Publish, int Tab, bool Pause, bool Formatted, OpenRule[] Rules);

public sealed record FieldBookmark(int Station,int ServerStation,decimal ReadChannel=1,decimal Interval=2,bool AutoReconnect=true);

public sealed record RedisConnectionInfo(string Database, bool ShortConnection, string WriteKey, string ReadKey,
    string Topic, string Pattern, string TargetHost, string TargetPort, string TargetDb, string Interval);
public sealed record KnxBookmark(string BridgePort, bool Mirror, string ConversionInput, string LocalGroup);
public sealed record ConnectionBookmark(
    string Id, string Form, string Name, string Host, int Port,
    ConnectionOptions? Modbus, PlcOptions? Plc, string Address, string DataType,
    TableDefinition Table, SeriesStyle[] Series, string ServerPort, bool IsServer,
    ModbusServerOptions? Server = null, PlcOptions? PlcServer = null, string? RobotUnit = null,
    int? ConnectionTimeout = null, int? ResponseTimeout = null,
    string? SeparateTarget = null, string ReadEncoding = "ASCII", string WriteEncoding = "ASCII",
    string Length = "1", string StringLength = "10", IecBookmark? Iec = null, TerminalBookmark? Terminal = null, CjtOptions? Cjt = null, TrendSettings? Trend = null, BatchSettings? Batch = null,
    ReceiverBookmark? Receiver = null, OpenBookmark? Open = null, SecsBookmark? Secs = null, HttpBookmark? Http = null, FieldBookmark? Field = null, KnxBookmark? Knx = null, RedisConnectionInfo? Redis = null)
{
    public static string ValidateName(string name)
    {
        var parts = name.Split(':', StringSplitOptions.TrimEntries);
        if (name.Length > 160 || parts.Length > 16 || parts.Any(string.IsNullOrWhiteSpace) || name.Any(char.IsControl))
            throw new ArgumentException("名称最多 160 字，分组之间使用英文冒号，组名和设备名不能为空。");
        return string.Join(':', parts);
    }
    [JsonIgnore]
    public string Detail => IsServer ? $"本机 · {ServerPort}" :
        (Plc?.Serial ?? Terminal?.Com) is { } com ? $"{com.Name} · {com.BaudRate}" : $"{Host}:{Port}";
    [JsonIgnore] public Bitmap Icon => DeviceCatalog.Page(Form).Icon;
}

public sealed record RecentDevice(string Form, DateTimeOffset Opened)
{
    [JsonIgnore] public DeviceNode Device => DeviceCatalog.Page(Form);
    [JsonIgnore] public string Time => Opened.LocalDateTime.ToString("MM-dd  HH:mm");
}

// Screen coordinates are physical pixels, client size uses Avalonia device-independent units.
public sealed record WindowPlacement(int Left, int Top, double Width, double Height, bool Maximized);
public sealed record WorkspacePreferences(bool PinWindow = false, bool RememberWindow = false, bool ConfirmExit = false,
    bool FixedPanel = false, bool ShowMilliseconds = false, bool QuietWrite = false,
    bool ContinueTimers = false, bool BoolAsBits = false, WindowPlacement? Placement = null);

public sealed record WorkspaceSettings
{
    public List<ConnectionBookmark> Saved { get; init; } = [];
    public List<RecentDevice> History { get; init; } = [];
    public List<string> Favorites { get; init; } = [];
    public bool Dark { get; init; }
    public WorkspacePreferences Preferences { get; init; } = new();
    public bool ClassicTree { get; init; } = true;
    public bool HslStart { get; init; } = true;
    public bool ReduceMotion { get; init; }
    public bool LockLayout { get; init; }
    public int SortOrder { get; init; }
    public string? Layout { get; init; }
}

// Settings never contain passwords, captured traffic, or the current contents of the data pool.
public sealed class WorkspaceStore(string? file = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public string PathName { get; } = file ?? Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "XbrCommunicationDemo", "workbench.json");
    public WorkspaceSettings Load()
    {
        if (!File.Exists(PathName)) return new();
        var settings = JsonSerializer.Deserialize<WorkspaceSettings>(File.ReadAllText(PathName), JsonOptions);
        if (settings == null || settings.Saved == null || settings.History == null)
            throw new InvalidDataException("无法解析本地工作台配置。");
        return settings;
    }

    public void Save(WorkspaceSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(PathName))!);
        var temporary = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(temporary, PathName, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
