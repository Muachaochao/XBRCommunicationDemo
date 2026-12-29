using System.IO.Ports;
using HslCommunication.Core.Device;
using HslCommunication.Profinet.Siemens;
using HslCommunication.Core.Pipe;

namespace Xbr.Communication;

public sealed record SerialSettings(string Name, int BaudRate = 9600, int DataBits = 8, string StopBits = "One",
    string Parity = "None", bool Rts = false, bool Dtr = false, int Delay = 0, bool ClearBeforeRead = false)
{
    public static SerialSettings Defaults(string form, string name = "") => form switch
    {
        "FormShineInLight" => new(name, BaudRate: 57600, Parity: "Even"),
        "FormDTSU6606" => new(name, BaudRate: 2400, Parity: "Even"),
        "FormMelsecSerial" or "FormOmronHostLink" or "FormOmronHostLinkCMode" or "FormDeltaDvpSerial" or
            "FormDeltaDvpSerialAscii" => new(name, DataBits: 7, Parity: "Even"),
        "FormMelsecLinks" or "FormInovanceLinks" or "FormFatekPrograme" =>
            new(name, DataBits: 7, Parity: "Even", StopBits: "Two"),
        "FormSiemensMPI" or "FormSiemensPPI" or "FormDLT645" or "FormDLT698" => new(name, Parity: "Even"),
        _ => new(name)
    };

    public void Validate()
    {
        if (string.IsNullOrEmpty(Name) || !Name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(Name.AsSpan(3), out var number) || number < 1)
            throw new ArgumentException("请选择可用的串口，例如 COM3。没有串口时可选择本机联调。");
        if (BaudRate <= 0 || DataBits is < 5 or > 8 || Delay < 0 ||
            StopBits is not ("One" or "OnePointFive" or "Two") || !Enum.GetNames<System.IO.Ports.Parity>().Contains(Parity))
            throw new ArgumentException("请检查波特率、数据位、停止位、校验和延时。");
    }

    internal PipeSerialPort CreatePipe(int timeout)
    {
        Validate();
        var pipe = new PipeSerialPort { ReceiveTimeOut = timeout, SleepTime = Delay, IsClearCacheBeforeRead = ClearBeforeRead };
        pipe.SerialPortInni(p =>
        {
            p.PortName = Name;
            p.BaudRate = BaudRate;
            p.DataBits = DataBits;
            p.StopBits = Enum.Parse<System.IO.Ports.StopBits>(StopBits);
            p.Parity = Enum.Parse<System.IO.Ports.Parity>(Parity);
            p.RtsEnable = Rts;
            p.DtrEnable = Dtr;
        });
        return pipe;
    }

    public static string[] PortNames() => SerialPort.GetPortNames().OrderBy(port => port.Length).ThenBy(port => port).ToArray();

    internal static void Open(DeviceSerialPort client, PlcOptions options, string host, int port)
    {
        if (options.Serial is { } settings)
        {
            client.CommunicationPipe = settings.CreatePipe(options.ReceiveTimeout);
            DeviceValues.Check(client.Open());
            if (client is SiemensMPI mpi && options.MpiHandshake) DeviceValues.Check(mpi.Handle());
            return;
        }
        // The simulated serial channel uses the same protocol encoder and a TCP pipe.
        // In particular an FX COM handshake cannot be performed on a TCP socket.
        PipeTcpNet tcp = client is SiemensMPI target ? new MpiPipe(host, port, target, options.MpiHandshake) : new PipeTcpNet(host, port);
        tcp.ConnectTimeOut = options.ConnectTimeout;
        tcp.ReceiveTimeOut = options.ReceiveTimeout;
        tcp.IsPersistentConnection = true;
        client.CommunicationPipe = tcp;
        // Keep protocol-level handshakes (e.g. Keyence CR/CC). The physical
        // FX programming port explicitly requires PipeSerialPort in Open().
        DeviceValues.Check(client is HslCommunication.Profinet.Melsec.MelsecFxSerial
            ? tcp.OpenCommunication() : client.Open());
        if (client is SiemensMPI mp && options.MpiHandshake) DeviceValues.Check(mp.Handle());
    }
}
