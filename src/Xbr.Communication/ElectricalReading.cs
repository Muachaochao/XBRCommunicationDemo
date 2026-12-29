using System.Globalization;
using HslCommunication.Instrument.Delixi;

namespace Xbr.Communication;

public sealed record ElectricalRow(string Name, string Unit, float A, float B, float C, float? Total = null);

public sealed record ElectricalReading(float Frequency, ElectricalRow[] Phases)
{
    public string ToDelimited()
    {
        static string Format(float? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
        var lines = Phases.Select(p => string.Join('\t', p.Name, p.Unit, Format(p.A), Format(p.B), Format(p.C), Format(p.Total)));
        return string.Join(Environment.NewLine, lines.Prepend("项目\t单位\tA 相\tB 相\tC 相\t合计")
            .Append("频率\tHz\t\t\t\t" + Format(Frequency)));
    }
}

public sealed partial class IndustrialPlcService
{
    // Words 768–790 on the loopback demo only. Voltages, currents, instantaneous
    // active/reactive/apparent power, power factors and grid frequency.
    public const string DelixiDemoWords =
        "[2206,2198,2214,1082,1124,1103,232,239,235,706,52,62,66,180,238,247,244,729,976,968,963,968,4998]";

    public Task<ElectricalReading> ReadElectricalAsync() => Run(() =>
    {
        if (Client is not DTSU6606Serial meter) throw new InvalidOperationException("请先连接 DTSU6606。");
        var info = Value(meter.ReadElectricalParameters());
        return new ElectricalReading(info.Frequency, [
            new("电压", "V", info.VoltageA, info.VoltageB, info.VoltageC),
            new("电流", "A", info.CurrentA, info.CurrentB, info.CurrentC),
            new("瞬时有功功率", "kW", info.InstantaneousActivePowerA, info.InstantaneousActivePowerB, info.InstantaneousActivePowerC, info.InstantaneousTotalActivePower),
            new("瞬时无功功率", "kvar", info.InstantaneousReactivePowerA, info.InstantaneousReactivePowerB, info.InstantaneousReactivePowerC, info.InstantaneousTotalReactivePower),
            new("瞬时视在功率", "kVA", info.InstantaneousApparentPowerA, info.InstantaneousApparentPowerB, info.InstantaneousApparentPowerC, info.InstantaneousTotalApparentPower),
            new("功率因数", "", info.PowerFactorA, info.PowerFactorB, info.PowerFactorC, info.TotalPowerFactor)
        ]);
    });
}
