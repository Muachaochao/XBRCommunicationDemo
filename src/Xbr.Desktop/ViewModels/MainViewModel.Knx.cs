namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsKnx => Page.Key == "FormKnx";
    public double KnxListHeight => Math.Clamp(PlotViewport - 366, 158, 510);
    public KnxPanel? Knx { get; private set; }

    private void InitializeKnx()
    {
        Host = "192.168.10.1";
        ServerPort = Port = "3671";
        Address = @"1\1\1";
        DataType = "Bool";
        WriteValue = "";
        ServerTransportIndex = 1;
        LoopbackOnly = true;
        Knx = new(this);
    }

    private async Task StartKnxExerciseAsync()
    {
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            await ConnectCore();
            WriteValue = "1";
            await Knx!.SendSwitchAsync();
            await Knx.FetchAsync();
            if (Result != "1") throw new InvalidOperationException("KNX 本机组值回读失败。");
            Log($"KNX 联调已启动 · UDP {ServerPort} · Modbus TCP {Knx.BridgePort}");
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }

    internal Task InvokeKnxAsync(Func<Task> work) => Run(work);
    internal void KnxMessage(string message) => Log(message);
    internal async Task ReportKnxLossAsync(string message)
    {
        if (pending != null) await pending.Task;
        if (closing || !IsConnected || Knx?.Service.IsConnected != false) return;
        await Run(async () =>
        {
            await DisconnectCore();
            HasError = true;
            Log(message);
        });
    }
}
