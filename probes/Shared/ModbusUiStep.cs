using System.Collections.Generic;

internal sealed class ModbusUiStep
{
    public string Type { get; }
    public string Button { get; }
    public string Address { get; }
    public int Length { get; }
    public string Value { get; }
    public int EncodingIndex { get; }
    public bool Write => Value.Length != 0;
    public string Operation => Type == "FC23" ? Type : (Write ? "Write " : "Read ") + Type;
    public bool Reject => Type == "Bool" && (Value == "On" || Value == "Off");
    public int Requests => Reject ? 0 : Type == "Int16" && !Write ? (Length + 119) / 120 : 1;

    private ModbusUiStep(string type, string button, string address, int length = 1, string value = "", int encodingIndex = 0)
    {
        Type = type;
        Button = button;
        Address = address;
        Length = length;
        Value = value;
        EncodingIndex = encodingIndex;
    }

    // Each format gets a fresh, identically seeded loopback fixture on each side.
    public static IEnumerable<ModbusUiStep> ForFormat(int format)
    {
        yield return new ModbusUiStep("Int32", "int", "100");
        yield return new ModbusUiStep("Int32", "int", "134", value: "305419896");
        yield return new ModbusUiStep("Int32", "int", "134");
        if (format != 2) yield break;
        yield return new ModbusUiStep("Int16", "short", "100");
        yield return new ModbusUiStep("Int16", "short", "100", value: "-123");
        yield return new ModbusUiStep("Int16", "short", "100");
        yield return new ModbusUiStep("Int16", "short", "101", value: "[1,-2,32767]");
        yield return new ModbusUiStep("Int16", "short", "101", 3);
        yield return new ModbusUiStep("UInt16", "ushort", "108", value: "65535");
        yield return new ModbusUiStep("UInt16", "ushort", "108");
        yield return new ModbusUiStep("Bool", "bool", "10", 9);
        yield return new ModbusUiStep("Bool", "bool", "10", value: "True");
        yield return new ModbusUiStep("Bool", "bool", "12", value: "[True,False,True,False,True]");
        yield return new ModbusUiStep("Float", "float", "110", value: "-12.5");
        yield return new ModbusUiStep("Float", "float", "110");
        yield return new ModbusUiStep("Double", "double", "112", value: "0.125");
        yield return new ModbusUiStep("Double", "double", "112");
        yield return new ModbusUiStep("Int16", "short", "150", value: "[1:5]");
        yield return new ModbusUiStep("Int16", "short", "150", 5);
        yield return new ModbusUiStep("Int16", "short", "160", value: "[3:-2]");
        yield return new ModbusUiStep("Int16", "short", "160", 6);
        yield return new ModbusUiStep("Int16", "short", "170", value: "[-7*4]");
        yield return new ModbusUiStep("Int16", "short", "170", 4);
        yield return new ModbusUiStep("Int16", "short", "176", value: "0xFFFE");
        yield return new ModbusUiStep("Int16", "short", "176");
        yield return new ModbusUiStep("Bool", "bool", "21", value: "On");
        yield return new ModbusUiStep("Bool", "bool", "21", value: "Off");
        yield return new ModbusUiStep("Bool", "bool", "21", value: "[On,Off,1,0]");
        yield return new ModbusUiStep("Bool", "bool", "21", value: "1");
        yield return new ModbusUiStep("Bool", "bool", "21", value: "0");
        string[] samples = { "XBR!", "点位", "电压", "联调", "功率", "ABCD", "温度" };
        int[] words = { 2, 2, 2, 3, 4, 2, 2 };
        for (int index = 0; index < samples.Length; index++)
        {
            var address = (500 + 10 * index).ToString();
            yield return new ModbusUiStep("String", "string", address, words[index], samples[index], index);
            yield return new ModbusUiStep("String", "string", address, words[index], encodingIndex: index);
        }
        foreach (int length in new[] { 119, 120, 121, 240 })
            yield return new ModbusUiStep("Int16", "short", "200", length);
        yield return new ModbusUiStep("FC23", "Readwrite", "120", 2, "00 11 00 22");
    }
}
