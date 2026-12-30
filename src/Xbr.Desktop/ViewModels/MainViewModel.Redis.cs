using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public bool IsRedis => Models.DeviceCatalog.RedisTitle(Page.Key) != null;
    public RedisPanel? Redis { get; private set; }
    public double RedisGridHeight => Math.Clamp(PlotViewport - 405, 164, 480);

    public double RedisElementHeight => Math.Clamp(PlotViewport - 419, 124, 480);
    public double RedisTreeHeight => RedisElementHeight + 110;

    private void InitializeRedis()
    {
        Host = "127.0.0.1";
        ServerPort = Port = "6379";
        Address = "A";
        WriteValue = "";
        LoopbackOnly = true;
        Redis = new(this);
    }

    private async Task StartRedisExerciseAsync()
    {
        try
        {
            await StartDemoServer();
            UseSimulatorAsClient();
            await ConnectCore();
            await Redis!.ExerciseAsync();
            Log($"Redis 本机练习已启动 · TCP {ServerPort} · {Redis.Description}");
        }
        catch { await DisconnectCore(); await StopSimulatorAsync(); throw; }
    }

    internal Task InvokeRedisAsync(Func<Task> action) => Run(action);
    internal void RedisMessage(string message) => Log(message);
}
