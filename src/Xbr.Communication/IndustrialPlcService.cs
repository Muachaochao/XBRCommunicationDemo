using System.Globalization;
using System.Text;
using HslCommunication;
using HslCommunication.Core;
using HslCommunication.Core.Device;
using HslCommunication.Robot.FANUC;
using HslCommunication.Profinet.Melsec;
using HslCommunication.Profinet.Omron;
using HslCommunication.Profinet.Siemens;

namespace Xbr.Communication;

// The same HSL client/server classes used by FormMelsecBinary, FormSiemens and FormOmron.
public sealed partial class IndustrialPlcService : TraceableDevice
{
    public static readonly string[] Protocols = PlcDrivers.All.Select(x => x.Label).ToArray();
    protected override IReadWriteNet? ActiveClient => client;
    private DeviceCommunication? client;
    public ModbusServerService Simulator { get; } = new();
    private MotorCapture? controller;
    public MotorSnapshot MotorData => client is MrcBenchClient test ? test.Snapshot : controller?.Get() ?? MotorSnapshot.Empty;
    public string Negotiated { get; private set; } = "";
    public bool IsConnected => client is not null;
    public bool IsServerRunning => Simulator.IsRunning;
    private event Action<string>? connectionMessage;
    public event Action<string>? Message
    {
        add { connectionMessage += value; Simulator.Message += value; }
        remove { connectionMessage -= value; Simulator.Message -= value; }
    }
    public static string DefaultAddress(int protocol) => PlcDrivers.All[protocol].Address;

    public Task ConnectAsync(int protocol, string host, int port, PlcOptions? options = null,
        string? meterPassword = null, string? meterOperator = null, string? webUser = null, string? webPassword = null) => Run(() =>
    {
        Validate(protocol, port);
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("主机不能为空。");
        CloseClient(); ResetBatch();
        var driver = PlcDrivers.All[protocol];
        options ??= driver.Defaults();
        if (driver.IsLsCpu)
        {
            if (options.Serial != null || !LsCpuBench.IsLocal(host, port))
                throw new InvalidOperationException("LS CPU 仅可连接当前工作台的回环模拟服务。按 F5 启动联调。");
            host = "127.0.0.1";
        }
        if (driver.IsMotor)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1";
            if (host == "127.0.0.1") options = options with { Motor = (options.Motor ?? new()) with { UseHardware = false } };
            else if (options.Motor?.UseHardware != true)
                throw new InvalidOperationException("当前为本机联调。连接控制器会持续发送输出，请先核对连接对象和控制器状态。");
        }
        bool symbolsLab = driver.IsS7Plus && S7TrainingServer.IsLocal(host, port);
        if (symbolsLab) host = "127.0.0.1";
        var next = symbolsLab ? new S7TrainingClient() : driver.CreateClient(options);
        try
        {
            if (next is HslCommunication.Profinet.OrientalMotor.OrientalMotorEipNet motor and not MrcBenchClient)
            {
                var feed = controller = new MotorCapture();
                motor.OnReceiveData += (_, eventArgs) =>
                {
                    var output = motor.Read("output[0]", MotorImages.Size);
                    feed.Update(motor.CipIoPort, eventArgs.Content, output.IsSuccess ? output.Content : [], null);
                };
            }
            if (next is HslCommunication.Instrument.DLT.Helper.IDlt645 meter && !driver.IsDlt1997)
            {
                if (!string.IsNullOrEmpty(meterPassword)) meter.Password = meterPassword;
                if (!string.IsNullOrEmpty(meterOperator)) meter.OpCode = meterOperator;
            }
            if (driver.IsDlt || driver.IsSiemensApi)
            {
                Traffic.Change(false, null);
                Traffic.Clear();
            }
            else Traffic.Attach(next);
            if (next is not SiemensWebApi) next.ReceiveTimeOut = options.ReceiveTimeout;
            if (next is SiemensWebApi web)
            {
                bool lab = SiemensApiBench.IsLocal(host, port);
                web.IpAddress = lab ? "127.0.0.1" : host;
                web.Port = port;
                web.UseHttps = !lab;
                web.Client.Timeout = TimeSpan.FromMilliseconds(options.ReceiveTimeout);
                web.UserName = lab ? "" : webUser ?? "";
                web.Password = lab ? "" : webPassword ?? "";
                try
                {
                    var login = web.ConnectServer();
                    if (!login.IsSuccess)
                        throw new InvalidOperationException($"Web API 登录失败（{login.ErrorCode}）。请核对地址、HTTPS 证书和登录信息。");
                }
                finally { web.Password = ""; }
            }
            else if (next is DeviceSerialPort serial)
                SerialSettings.Open(serial, options, host, port);
            else if (next is DeviceTcpNet endpoint)
            {
                endpoint.IpAddress = host;
                endpoint.Port = port;
                endpoint.ConnectTimeOut = options.ConnectTimeout;
                Check(endpoint.ConnectServer());
                if (next is MrcBenchClient local && !SpinWait.SpinUntil(() => local.IsReady, options.ReceiveTimeout))
                    throw new TimeoutException("已建立 TCP 会话，但未收到本机 MRC 周期数据。");
            }
            else if (next is DeviceUdpNet udp)
            {
                udp.IpAddress = host;
                udp.Port = port;
            }
            else throw new NotSupportedException(driver.Label);
            if (driver.HasCipBrowser && next is HslCommunication.Profinet.AllenBradley.AllenBradleyNet ab)
                cipDirectory = new CipDirectory(ab);
            if (driver.IsS7Plus) symbols = new S7Project(next);
            client = next;
        }
        catch { controller = null; Traffic.Detach(); next.Dispose(); throw; }
        Negotiated = next switch
        {
            MrcBenchClient local => $"UDP {local.Snapshot.Port} · {local.RPITime} ms",
            HslCommunication.Profinet.OrientalMotor.OrientalMotorEipNet motor => $"UDP {motor.CipIoPort} · {motor.RPITime} ms",
            LsCpuBenchClient => "本机透传 · 单字",
            SiemensWebApi web => web.UseHttps ? "HTTPS" : "本机模拟 · HTTP",
            S7TrainingClient => S7Training.Notice,
            SiemensS7Plus plus => $"PDU {plus.PDULength} B · 会话 0x{plus.SessionID:X8}",
            SiemensS7Net s => $"PDU {s.PDULength} B",
            OmronFinsNet f => $"SA1 {f.SA1}  ·  DA1 {f.DA1}",
            _ => ""
        };
        connectionMessage?.Invoke($"已连接 {Protocols[protocol]} {host}:{port}");
    });
    public Task DisconnectAsync() => gate.ReleaseResourceAsync(() => client != null, () => { CloseClient(); Traffic.Change(false, null); });
    public Task StartServerAsync(int protocol, int port, PlcOptions? options = null)
    {
        Validate(protocol, port);
        var driver = PlcDrivers.All[protocol];
        return Simulator.StartDeviceAsync(driver, port, options ?? driver.Defaults());
    }
    public Task StopServerAsync() => Simulator.StopAsync();
    public Task<string> ReadAsync(string address, string type, ushort count, bool local = false, string? encoding = null) => local
        ? Simulator.ReadLocalAsync(address, type, count)
        : Run(() => DeviceValues.Read(Client, address, type, count, encoding));
    public Task WriteAsync(string address, string type, string text, bool local = false, string? encoding = null) => local
        ? Simulator.WriteLocalAsync(address, type, text)
        : Run(() => DeviceValues.Write(Client, address, type, text, encoding));
    public static readonly string[] FanucKeys = typeof(FanucData).GetProperties().Select(property => property.Name).ToArray();
    public Task<string> ReadFanucAsync(string property) => Run(() =>
    {
        if (Client is not FanucInterfaceNet fanuc || !FanucKeys.Contains(property))
            throw new ArgumentException("请选择 FANUC 数据项目。");
        return Value(fanuc.ReadString(property));
    });
    public Task<string> ReadEstunAsync() => Run(() =>
    {
        if (Client is not HslCommunication.Robot.Estun.EstunTcpNet robot) throw new InvalidOperationException("请先连接埃斯顿控制器。");
        var data = Value(robot.ReadRobotData());
        return System.Text.Json.JsonSerializer.Serialize(data, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    });
    public Task<string> RawAsync(string hex, bool core) => Run(() => Convert.ToHexString(Value(
        Client.ReadFromCoreServer(Convert.FromHexString(string.Concat(hex.Where(c => !char.IsWhiteSpace(c)))), true, core))));
    public Task SaveMemoryAsync(string path) => Simulator.SaveMemoryAsync(path);
    public Task LoadMemoryAsync(string path) => Simulator.LoadMemoryAsync(path);
    private void CloseClient()
    {
        var previous = client;
        cipDirectory = null;
        symbols = null;
        client = null;
        controller = null;
        try
        {
            if (previous is SiemensWebApi web) web.ConnectClose();
            if (previous is DeviceTcpNet tcp) tcp.ConnectClose();
            if (previous is DeviceSerialPort serial) serial.Close();
        }
        finally { Traffic.Detach(); previous?.Dispose(); }
    }
    private DeviceCommunication Client => client ?? throw new InvalidOperationException("请先连接设备。");
    private static void Validate(int protocol, int port)
    {
        if (protocol < 0 || protocol >= Protocols.Length) throw new ArgumentException("未知 PLC 协议。");
        if (port is < 1 or > 65535) throw new ArgumentException("端口须在 1–65535。");
    }
    private Task Run(Action action) => gate.LockAsync(() => Task.Run(action));
    private Task<T> Run<T>(Func<T> action) => gate.LockAsync(() => Task.Run(action));
}
