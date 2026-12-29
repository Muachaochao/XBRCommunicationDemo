using System.Text.RegularExpressions;
using System.Text.Json;
using Xbr.Communication;

var checks = new List<object>();
var failures = 0;
static void Assert(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}
static void Same(string expected, string actual) => Assert(expected == actual, $"Expected {expected}, got {actual}");

async Task Verify(string name, Func<Task> test)
{
    try
    {
        await test();
        checks.Add(new { name, passed = true });
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error.GetBaseException().Message}");
        checks.Add(new { name, passed = false, error = error.GetBaseException().Message });
    }
}


static string ConvertValue(string operation, string text, string type = "Int32", string order = "DCBA", bool reverse = false)
    => DataConversion.ConvertValue(operation, text, type, order, reverse, "1970-1-1 08:00:00").Text;

Task Case(string name, Action action) => Verify(name, () => { action(); return Task.CompletedTask; });
static void Reject(Action test)
{
    try { test(); }
    catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or InvalidOperationException or RegexMatchTimeoutException) { return; }
    throw new Exception("Invalid input was accepted");
}

foreach (var (order, expected, word) in new[] {
    ("ABCD","12 34 56 78","12 34"),("BADC","34 12 78 56","34 12"),
    ("CDAB","56 78 12 34","12 34"),("DCBA","78 56 34 12","34 12")
})
{
    await Case(order + " word and double-word bytes", () =>
    {
        Same(expected, ConvertValue("forward", "305419896", "Int32", order));
        Same(word, ConvertValue("forward", "4660", "UInt16", order));
    });
    foreach (var (type, input) in new[] {
        ("Byte","[0,1,255]"),("Int16","[-32768,32767]"), ("UInt16","[0,65535]"),
        ("Int32","[-2147483648,2147483647]"), ("UInt32","[0,4294967295]"),
        ("Int64","[-9223372036854775808,9223372036854775807]"),("UInt64","[0,18446744073709551615]"),
        ("Float","[-1.5,2.75]"),("Double","[3.141592653589793,-123456.25]")
    })
        await Case(type + " round trip " + order, () => Same(input, ConvertValue("reverse", ConvertValue("forward", input, type, order), type, order)));
}

foreach (var type in DataConversion.Types.Where(DataConversion.IsText).Concat(["Base64", "XML", "JSON"]))
    await Case("Encoding " + type, () =>
    {
        string text = type == "Base64" ? "QUJD" : type is "ASCII" or "ANSI" ? "Line_A" : "温度 <A> & \"阀\"";
        Same(text, ConvertValue("reverse", ConvertValue("forward", text, type), type));
    });

await Case("Reverse by word with HSL odd trailing byte", () =>
{
    Same("42 41 00 43", ConvertValue("forward", "ABC", "ASCII", reverse: true));
    Same("ABCD", ConvertValue("reverse", "42 41 44 43", "ASCII", reverse: true));
});
await Case("Date and time offsets", () =>
{
    Same("1970-01-01 08:00:01", ConvertValue("forward", "1", "时间 · 秒"));
    Same("1970-01-01 08:00:00.001", ConvertValue("forward", "1", "时间 · 毫秒"));
    Same("-1", ConvertValue("reverse", "1970-01-01 07:59:59", "时间 · 秒"));
});
await Case("URL, deflate, Unicode", () =>
{
    const string value = "读写 / A+B &C";
    Same(value, ConvertValue("unurl", ConvertValue("url", value, "UTF8"), "UTF8"));
    Same(value, ConvertValue("inflate", ConvertValue("deflate", value)));
});
await Case("Reject malformed / partial / excessive numeric inputs", () =>
{
    Reject(() => ConvertValue("reverse", "AB"));
    Reject(() => ConvertValue("reverse", "12 34 56 7"));
    Reject(() => ConvertValue("reverse", "12 34 56 ZZ"));
    Reject(() => ConvertValue("forward", "65536", "UInt16"));
    Reject(() => ConvertValue("forward", "[12*65536]"));
});
foreach (var (name, pattern) in RegexTool.Samples)
    await Case("Regex example " + name, () => Assert(RegexTool.Process("ABC", pattern, "None", false, "x").Code.Contains("RegexOptions"), name));

await Case("Match groups, replacement templates, C# quoting", () =>
{
    var parsed = RegexTool.Process("D110=1.2\nD120=3.4", @"D(\d+)=([\d.]+)", "None", true, "$1 → $2");
    Same("110 → 1.2\n120 → 3.4", parsed.Text);
    Assert(parsed.Code.Contains("\\n") && parsed.Code.Contains(@"\\d"), "Invalid code escape");
    Same("A12", RegexTool.Process("a12", "[A-Z]", "IgnoreCase", true, "x.ToUpper()").Text);
});
await Case("Regex rejects malformed and excessive operations", () =>
{
    Reject(() => RegexTool.Process("text", "[", "None", false, "x"));
    Reject(() => RegexTool.Process(new string('x', 12000), ".", "None", false, "x"));
    Reject(() => RegexTool.Process(new string('x', 4096) + "!", "^(x+)+$", "None", false, "x"));
});
await Case("Sequence persistence with separate ABC and XYZ prefixes", () =>
{
    string path = Path.Combine(Path.GetTempPath(), "xbr-number-" + Guid.NewGuid().ToString("N") + ".txt");
    try
    {
        var a = OrderTool.Next(path, "ABC");
        var b = OrderTool.Next(path, "XYZ");
        Assert(a.Text.StartsWith("ABC") && a.Text.EndsWith("0000001") && b.Text.StartsWith("XYZ") && b.Text.EndsWith("0000002"), "Counter not shared");
        OrderTool.Demo();
        Assert(OrderTool.Next(path, "X").Text.EndsWith("0000003"), "Demo affected persisted count");
    }
    finally { File.Delete(path); File.Delete(path + ".lock"); File.Delete(path + ".new"); }
});
await Case("One million in-memory orders", () => Assert(OrderTool.Measure(default).Text.EndsWith("1000000"), "Wrong final sequence"));
for (int i = 0; i < FrameCodec.Checks.Length; i++)
{
    var example = FrameCodec.Checks[i];
    await Case("WinForms " + example.Name + " sample", () =>
    {
        var text = example.Input + (i == 0 ? " 84 0A" : "");
        var result = FrameCodec.Check(text, example.Encoding == "ASCII", i, "A001", "FFFF",
            example.Left.ToString(), example.Right.ToString(), true);
        Assert(result.Summary.Contains("校验通过"), result.Summary + " " + result.Text);
        // Change exactly one byte, preserving the original control characters and frame length.
        var index = i switch { 0 => 1, 1 => 2, 2 => 4, _ => text.Length - 1 };
        string bad = text[..index] + (text[index] == '0' ? '1' : '0') + text[(index + 1)..];
        Assert(FrameCodec.Check(bad, example.Encoding == "ASCII", i, "A001", "FFFF",
            example.Left.ToString(), example.Right.ToString(), true).Summary.Contains("不通过"), "Bad frame accepted");
    });
}
Directory.CreateDirectory("docs/baseline");
var report = new { total = checks.Count, passed = failures == 0, failures, checks };
await File.WriteAllTextAsync("docs/baseline/utilities.json", JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Local utilities: {checks.Count - failures}/{checks.Count}");
return failures == 0 ? 0 : 1;
