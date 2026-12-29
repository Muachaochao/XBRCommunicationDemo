using System.Text;
using Xbr.Communication;

internal static class RegisterExampleCases
{
    public static void Generate()
    {
        var code = new StringBuilder("using HslCommunication.ModBus;\nusing HslCommunication.Profinet.Siemens;\ninternal static class CompiledSamples\n{\n");
        var count = 0;
        void Add(string text, bool siemens = false)
        {
            if (!text.StartsWith("var ") && !text.StartsWith("System.Text.Encoding.")) throw new InvalidOperationException(text);
            string client = siemens ? "SiemensS7Net" : "ModbusTcpNet";
            code.AppendLine($"    public static void Case{++count}({client} device)\n    {{");
            foreach (var line in text.Split('\n')) code.Append("        ").AppendLine(line);
            code.AppendLine("    }");
        }
        const string address = "s=1;100";
        foreach (var (type, value) in new (string, string)[]
        {
            ("Bool", "true"), ("Byte", "255"), ("Int16", "-32768"), ("UInt16", "65535"),
            ("Int32", "-2147483648"), ("UInt32", "4294967295"), ("Int64", "-9223372036854775808"),
            ("UInt64", "18446744073709551615"), ("Float", "2.5e-12"), ("Double", "-3.4E27")
        })
        {
            var singleByte = type == "Byte";
            Add(RegisterExamples.Read(address, type, 1, null), singleByte);
            Add(RegisterExamples.Read(address, type, 4, null));
            Add(RegisterExamples.Write(address, type, value, null), singleByte);
            Add(RegisterExamples.Write(address, type, $"[{value},{value}]", null));
        }
        Add(RegisterExamples.Read(address, "Hex", 4, null));
        Add(RegisterExamples.Write(address, "Hex", "12 34 00 FF", null));
        Add(RegisterExamples.Write(address, "Int16", "[-2:2]", null));
        Add(RegisterExamples.Write(address, "Bool", "[On,Off]", null));
        Add(RegisterExamples.Write(address, "UInt16", "[0x1122,0x3344]", null));
        Add(RegisterExamples.Read("DB1.24", "S7 STRING", 1, null), true);
        Add(RegisterExamples.Write("DB1.24", "S7 STRING", "演示", null), true);
        const string escaped = "中英文 \"引号\"\n下一行\t\\路径\\file\0末尾";
        foreach (var encoding in new[] { "ASCII", "Unicode", "Unicode-big", "UTF8", "UTF32", "ANSI", "GB2312" })
        {
            Add(RegisterExamples.Read(address, "String", 16, encoding));
            Add(RegisterExamples.Write("A\"\nB", "String", escaped, encoding));
        }
        code.AppendLine("}");
        Directory.CreateDirectory("artifacts");
        File.WriteAllText("artifacts/RegisterExamples.generated.cs", code.ToString());
        Console.WriteLine($"Generated {count} HSL snippets for compile-only verification.");
    }
}
