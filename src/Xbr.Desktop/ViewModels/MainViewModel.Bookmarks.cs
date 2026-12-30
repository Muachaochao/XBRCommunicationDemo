using Xbr.Communication;
using Xbr.Desktop.Models;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public string? BookmarkId { get; set; }

    public ConnectionBookmark Snapshot(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入连接名称。");
        if (string.IsNullOrWhiteSpace(Host) || !int.TryParse(Port, out var port) || port is < 1 or > 65535)
            throw new ArgumentException("主机地址或端口无效。");
        if (!int.TryParse(ServerPort, out var serverPort) || serverPort is < 1 or > 65535)
            throw new ArgumentException("模拟服务端口无效。");
        var modbus = IsModbus ? Options() : null;
        modbus?.Validate();
        var server = IsModbus || IsFreedom ? ServerOptions() : null;
        server?.Validate();
        return new(id, Page.Key, name.Trim(), Host, port, modbus, IsField || IsFreedom || IsCjt ? DeviceChannelOptions() : IsIndustrial ? IndustrialOptions() : null,
            IsMessaging ? (IsMqtt ? PublishTopic : MessagePath) : Address, DataType, TableSnapshot(), Tags.Select(row => new SeriesStyle(row.IsPlotted, row.CurveColor, row.CurveDashed)).ToArray(),
            ServerPort, Redis != null ? Redis.IsLocalTab : IsKnx ? Knx?.Tab == 2 : Field!=null?Field.Server:IsReader ? ReaderTab == 1 : IsIec ? IecTab == 1 : IsMessaging ? MessageTab == 1 :
                IsCnc ? CncTab == 1 : IsRobot ? RobotTab == 1 : SelectedTab == ServerTab, server, IsIndustrial ? IndustrialOptions(true) : null,
            HasRobotUnit ? RobotUnit : null, int.Parse(ConnectTimeout), int.Parse(ReceiveTimeout),
            SeparateWriteAddress ? WriteAddress : null, ReadEncoding, WriteEncoding, Length, StringLength,
            IsIec ? new IecBookmark(Station, ServerStation, IecCount, IecKind) : null, Terminal?.Snapshot(), IsCjt ? WaterOptions() : null,
            ShowRegisterTabs ? new(CurveCaption, CurveSmooth, CurveStrokeWidth, CurveWindowMinutes) : null,
            ShowRegisterTabs ? new(BatchAddress, BatchCount, BatchDisplay, BatchLineCount, BatchReverse, BatchParseEnabled,
                BatchParseRows.Select(row => row.Definition()).ToArray()) : null,
            IsReceiver ? new(IsUdp, InputRemote, InputRemotePort, ScalePort, ScaleLimit, IncludeScaleTime) : null, Tightening?.Snapshot(), Secs?.Snapshot(), Web?.Snapshot(),
            Field==null?null:new FieldBookmark(int.Parse(Station), int.Parse(ServerStation),Field.ReadChannel,Field.Interval,Field.AutoReconnect), Knx?.Snapshot(), Redis?.Snapshot());
    }

    private ModbusServerOptions ServerOptions() => new(
        Port: int.Parse(ServerPort), SecondaryPort: HasSecondPort ? int.Parse(ServerSecondaryPort) : 1503,
        Station: byte.Parse(ServerStation), DataFormat: ServerFormatIndex, Transport: ServerTransports[ServerTransportIndex],
        AddressMapping: ServerMappings[ServerMappingIndex], RemoteWrite: ServerRemoteWrite, StringReverse: ServerStringReverse,
        RtuOverTcp: ServerRtuOverTcp, StationIsolation: ServerStationIsolation, WriteMaskCode: ServerWriteMaskCode,
        Ipv6: ServerIpv6, LoopbackOnly: LoopbackOnly);

    public void Restore(ConnectionBookmark saved)
    {
        if (!CanQuickStart || saved.Form != Page.Key) throw new InvalidOperationException("连接配置与设备不匹配。");
        if (saved.Table.Tags.Count > 200) throw new ArgumentException("每张点表最多 200 项。");
        BookmarkId = saved.Id;
        DisplayName = saved.Name;
        Host = saved.Host;
        Port = saved.Port.ToString();
        if (saved.Plc is { } preset && SeriesNames.Contains(preset.Series)) PlcSeries = preset.Series;
        Address = BatchAddress = saved.Address;
        DataType = Types.Contains(saved.DataType) ? saved.DataType : Types[0];
        SeparateWriteAddress = saved.SeparateTarget != null;
        WriteAddress = saved.SeparateTarget ?? "";
        ReadEncoding = TextEncodings.Contains(saved.ReadEncoding) ? saved.ReadEncoding : "ASCII";
        WriteEncoding = TextEncodings.Contains(saved.WriteEncoding) ? saved.WriteEncoding : "ASCII";
        Length = saved.Length ?? "1";
        StringLength = saved.StringLength ?? "10";
        ServerPort = saved.ServerPort;
        if (saved.ConnectionTimeout is > 0) ConnectTimeout = saved.ConnectionTimeout.Value.ToString();
        if (saved.ResponseTimeout is > 0) ReceiveTimeout = saved.ResponseTimeout.Value.ToString();
        SelectedTab = saved.IsServer ? ServerTab : IsCipBrowser ? CipBrowserTab : 0;
        if (Redis != null)
        {
            Redis.Restore(saved.Redis, saved.IsServer);
            LoopbackOnly = true;
            return;
        }
        if (Knx != null)
        {
            Knx.Restore(saved.Knx, saved.IsServer);
            LoopbackOnly = true;
            return;
        }
        if (Web != null)
        {
            if (saved.Http is { } prefs) Web.Restore(prefs);
            else Web.Tab = saved.IsServer ? 2 : 0;
            LoopbackOnly = true;
            return;
        }
        if (Secs != null)
        {
            if (saved.Secs is { } prefs) Secs.Restore(prefs);
            else Secs.Tab = saved.IsServer ? 3 : 0;
            LoopbackOnly = true;
            return;
        }
        if (Tightening != null)
        {
            if (saved.Open is { } state) Tightening.Restore(state);
            else Tightening.Tab = saved.IsServer ? 4 : 0;
            LoopbackOnly = true;
            return;
        }
        if (IsReceiver)
        {
            if (saved.Receiver is { } view)
            {
                ServerTransportIndex = IsSick && view.Udp ? 1 : 0;
                InputRemote = view.RemoteIp;
                InputRemotePort = view.RemotePort;
                ScalePort = view.SerialPort;
                IncludeScaleTime = view.IncludeTime;
                if (double.IsFinite(view.ScaleLimit) && view.ScaleLimit is > 0 and <= 1e9)
                {
                    ScaleLimit = view.ScaleLimit;
                    ScaleMaximum = view.ScaleLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            LoopbackOnly = true;
            Log("已加载接收参数。未启动监听、连接远端或打开串口。");
            return;
        }
        if(Field!=null)
        {
            Field.Tab=saved.IsServer?1:0;
            if(IsSerial)
            {
                SerialKindIndex=saved.Plc?.Serial==null ?1:0;
                if(saved.Plc?.Serial is { } channel)ApplySerial(channel);
            }
            if(saved.Field is { } prefs)
            {
                Station=prefs.Station.ToString();
                ServerStation=prefs.ServerStation.ToString();
                Field.Interval=prefs.Interval;
                Field.ReadChannel=prefs.ReadChannel;
                Field.AutoReconnect=prefs.AutoReconnect;
            }
            Log("已恢复设备参数，未连接或发送指令。");
            return;
        }
        if (IsReader)
        {
            ReaderTab = saved.IsServer ? 1 : 0;
            Log("已加载读码设备参数，未发送命令。");
            return;
        }
        if (Terminal is { } debug)
        {
            debug.Restore(saved.Terminal);
            Log("已加载调试参数，未启动收发。");
            return;
        }
        if (IsIec)
        {
            IecTab = saved.IsServer ? 1 : 0;
            if (saved.Iec is { } station)
            {
                Station = station.Station;
                ServerStation = station.ServerStation;
                IecCount = station.PointCount;
                IecKind = Math.Clamp(station.Kind, 0, 5);
            }
            Log("已加载 IEC 104 站点参数。");
            return;
        }
        if (IsMessaging)
        {
            MessageTab = saved.IsServer ? 1 : 0;
            if (IsMqtt) PublishTopic = TopicFilter = saved.Address;
            else MessagePath = saved.Address;
            Log("已加载消息连接，请按需填写登录信息。");
            return;
        }
        if (IsCnc)
        {
            CncTab = saved.IsServer && HasCncSimulator ? 1 : 0;
            CncIndex = Math.Max(0, Array.FindIndex(CncOperations, operation => operation.Method == saved.Address));
            Address = CncOperations[CncIndex].Method;
            Log("已加载 CNC 连接参数，请手动启动或连接。");
            return;
        }
        if (IsRobot)
        {
            if (saved.RobotUnit != null) RobotUnit = saved.RobotUnit;
            RobotTab = saved.IsServer ? 1 : 0;
            var index = Array.FindIndex(RobotRequests, request => request.Address == saved.Address);
            RobotIndex = index < 0 ? RobotRequests.Length - 1 : index;
            Address = saved.Address;
            Log("已加载机器人连接地址，请按需填写登录信息。");
            return;
        }
        if (saved.Modbus is { } modbus)
        {
            modbus.Validate();
            ApplyModbus(modbus);
            MessageCheck = modbus.CheckMessageId;
        }
        if (saved.Plc is { } plc)
        {
            if (IsFreedom) SeparateWriteAddress = true;
            if (IsSerial)
            {
                SerialKindIndex = plc.Serial == null ? 1 : 0;
                if (plc.Serial != null) ApplySerial(plc.Serial);
            }
            if (IsMotor && plc.Motor is { } motor)
            {
                MotorRunIdle = motor.RunIdleHeader.ToString();
                MotorRpi = motor.RPITime.ToString();
                MotorTimeout = motor.ActualTimeout.ToString();
                MotorHardware = false;
            }
            FrameFormat = plc.FrameFormat.ToString();
            LinkWait = plc.WaitTime.ToString();
            SumCheck = plc.SumCheck;
            MpiHandshake = plc.MpiHandshake;
            UseKeyenceStation = plc.UseStation;
            StationCheck = plc.StationCheck;
            AddressZero = plc.AddressStartWithZero;
            ConnectTimeout = plc.ConnectTimeout.ToString();
            ReceiveTimeout = plc.ReceiveTimeout.ToString();
            NetworkNumber = plc.NetworkNumber.ToString();
            NetworkStation = plc.NetworkStation.ToString();
            TargetIo = plc.TargetIO.ToString("X4");
            BitToWord = plc.BitToWord;
            Rack = plc.Rack.ToString();
            Slot = plc.Slot.ToString();
        CipRoute = HasCipBrowser ? plc.CipRoute : "";
            Pdu = plc.Pdu.ToString();
            LocalTsap = plc.LocalTsap?.ToString("X4") ?? "";
            DestinationTsap = plc.DestinationTsap?.ToString("X4") ?? "";
            S7Type = plc.ConnectionType ?? 0;
            FinsUnit = plc.Unit.ToString();
            SourceNode = plc.Source.ToString();
            DestinationNode = plc.Destination?.ToString() ?? "";
            GatewayCount = plc.GatewayCount.ToString();
            ServiceId = plc.ServiceId.ToString();
            Station = plc.Station.ToString();
            ContextCheck = plc.ContextCheck;
            ContextAutoIncrement = plc.ContextAutoIncrement;
            CheckCrc = plc.CheckCrc;
            FormatIndex = plc.DataFormat;
            StringReverse = plc.StringReverse;
            ReceiveUntilEmpty = plc.ReceiveUntilEmpty;
            FinsType = plc.CvSeries ? 1 : 0;
            CopySid = plc.CopySid;
            FxNewVersion = plc.FxNewVersion;
            RobotEncoding = plc.Encoding;
        }
        if (saved.Server is { } server)
        {
            server.Validate();
            ServerTransportIndex = Array.IndexOf(ServerTransports, server.Transport);
            ServerStation = server.Station.ToString();
            ServerSecondaryPort = server.SecondaryPort.ToString();
            ServerMappingIndex = Array.IndexOf(ServerMappings, server.AddressMapping);
            ServerFormatIndex = server.DataFormat;
            ServerRemoteWrite = server.RemoteWrite;
            ServerStringReverse = server.StringReverse;
            ServerStationIsolation = server.StationIsolation;
            ServerWriteMaskCode = server.WriteMaskCode;
            ServerIpv6 = server.Ipv6;
            ServerRtuOverTcp = server.RtuOverTcp;
        }
        if (saved.PlcServer is { } simulator)
        {
            ReaderBlockSize = simulator.ReaderBlockSize.ToString();
            ServerRemoteWrite = simulator.RemoteWrite;
            ServerStation = simulator.Station.ToString();
            CreateTagWithWrite = simulator.CreateTagWithWrite;
            ServerStringReverse = simulator.StringReverse;
            ServerFormatIndex = simulator.DataFormat;
        }
        LoopbackOnly = true;
        if (IsCjt && saved.Cjt is { } meter)
        {
            Station = ServerStation = meter.Station;
            CjtType = meter.Instrument.ToString("X2");
            CjtMatch = meter.Match; MeterFe = meter.Fe;
            MeterIdentifiers = Address;
        }
        if (IsDlt && saved.Plc is { } meterClient) RestoreMeter(meterClient, saved.PlcServer);
        else LocalAddress = InitialAddress;
        if (saved.Trend is { } trend)
        {
            CurveCaption = trend.Title;
            CurveSmooth = trend.Smooth;
            CurveStrokeWidth = Math.Clamp(trend.Width, 1, 8);
            CurveWindowMinutes = trend.Minutes;
        }
        if (saved.Batch is { } batch)
        {
            BatchAddress = batch.Address;
            BatchCount = batch.Count;
            BatchDisplay = BatchDisplays.Contains(batch.Display) ? batch.Display : "Hex";
            BatchLineCount = batch.LineCount;
            BatchReverse = batch.Reverse;
            BatchParseEnabled = batch.Parse;
            BatchParseRows.Clear();
            foreach (var field in batch.Layout)
                BatchParseRows.Add(new() { Name = field.Name, Type = field.Type, Length = field.Length, ByteIndex = field.ByteIndex.ToString() });
            SelectedBatchParseRow = BatchParseRows.FirstOrDefault();
        }
        ApplyTable(saved.Table);
        for (int index = 0; index < Math.Min(Tags.Count, saved.Series.Length); index++)
        {
            var row = Tags[index];
            row.CurveColor = saved.Series[index].Color;
            row.CurveDashed = saved.Series[index].Dashed;
            row.IsPlotted = saved.Series[index].Plot;
        }
        Log("已加载保存的参数和点表，等待手动连接");
    }

    private void ApplyModbus(ConnectionOptions options)
    {
        Host = options.Host;
        Port = options.Port.ToString();
        Station = options.Station.ToString();
        ConnectTimeout = options.ConnectTimeout.ToString();
        ReceiveTimeout = options.ReceiveTimeout.ToString();
        FormatIndex = options.DataFormat;
        AddressMappingIndex = Array.IndexOf(AddressMappings, options.AddressMapping);
        AddressZero = options.AddressStartWithZero;
        StringReverse = options.StringReverse;
        StationCheck = options.StationCheck;
        Disable06 = options.DisableFunctionCode06;
        Broadcast = options.BroadcastStation == -1 ? "" : options.BroadcastStation.ToString();
        BatchLength = options.WordReadBatchLength.ToString();
    }
}
