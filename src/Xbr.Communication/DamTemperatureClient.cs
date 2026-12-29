using HslCommunication;
using HslCommunication.ModBus;
using HslCommunication.Instrument.Temperature;

namespace Xbr.Communication;

internal sealed class DamTemperatureClient : DAM3601
{
    // HSL 13.0.4 accepts a 128-channel request but the override only sends its first RTU block.
    public override OperateResult<byte[]> Read(string address, ushort length)
    {
        if (length <= 120) return base.Read(address, length);
        var plan = ModbusInfo.BuildReadModbusCommand(address, length, Station, AddressStartWithZero, 16);
        if (!plan.IsSuccess) return OperateResult.CreateFailedResult<byte[]>(plan);
        using var data = new MemoryStream();
        foreach (var command in plan.Content)
        {
            var step = ReadFromCoreServer(command);
            if (!step.IsSuccess) return step;
            if (command[1] is 3 or 4 && step.Content.Length != (command[4] * 256 + command[5]) * 2)
                return new OperateResult<byte[]>("DAM3601 应答中的寄存器数量不完整。");
            data.Write(step.Content);
        }
        return OperateResult.CreateSuccessResult(data.ToArray());
    }
}

public sealed partial class IndustrialPlcService
{
    public const int TemperatureChannels = 128;

    public Task<float[]> ReadTemperaturesAsync() => Run(() =>
    {
        if (Client is not DAM3601 sensor) throw new InvalidOperationException("请先连接 DAM3601。");
        var data = Value(sensor.ReadAllTemperature());
        if (data.Length != TemperatureChannels || data.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("DAM3601 未返回完整的 128 路数据。");
        return data;
    });

    public static string DamDemoWords => "[" + string.Join(",", Enumerable.Range(0, TemperatureChannels)
        .Select(index => (short)Math.Round((19 + index * .09 + 4 * Math.Sin(index / 11d)) * 16))) + "]";
}
