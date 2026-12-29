using HslCommunication.BasicFramework;
using Newtonsoft.Json;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Xbr.Communication;

public static class RegexTool
{
    // The last WinForms shortcut displayed two examples with a literal "或" between them.
    public static readonly Dictionary<string, string> Samples = new()
    {
        ["中文"] = @"[\u4e00-\u9fa5]",
        ["Email"] = @"[\w!#$%&'*+/=?^_`{|}~-]+(?:\.[\w!#$%&'*+/=?^_`{|}~-]+)*@(?:[\w](?:[\w-]*[\w])?\.)+[\w](?:[\w-]*[\w])?",
        ["身份证"] = @"^(\d{6})(\d{4})(\d{2})(\d{2})(\d{3})([0-9]|X)$",
        ["IPv4"] = @"((2(5[0-5]|[0-4]\d))|[0-1]?\d{1,2})(\.((2(5[0-5]|[0-4]\d))|[0-1]?\d{1,2})){3}",
        ["HTML 标记"] = @"<(\S*?)[^>]*>.*?|<.*? />",
        ["手机号"] = @"^(13[0-9]|14[5|7]|15[0|1|2|3|4|5|6|7|8|9]|18[0|1|2|3|5|6|7|8|9])\d{8}$",
        ["日期"] = @"^\d{4}-\d{1,2}-\d{1,2}",
        ["英文数字"] = @"^[A-Za-z0-9]+$",
        ["英文数字 4–40"] = @"^[A-Za-z0-9]{4,40}$",
    };
    public static readonly string[] Options = Enum.GetNames<RegexOptions>();

    public static ConversionResult Process(string input, string pattern, string option, bool replace, string replacement)
    {
        if (input.Length == 0 || pattern.Length == 0) throw new ArgumentException("请填写待处理文本和表达式。");
        if (input.Length > 131072 || pattern.Length > 2048 || replacement.Length > 512)
            throw new ArgumentException("输入、表达式和替换模板分别限制为 131072、2048 和 512 个字符。");
        var options = Enum.Parse<RegexOptions>(option);
        var regex = new Regex(pattern, options, TimeSpan.FromMilliseconds(250));
        var timer = Stopwatch.StartNew();
        int count = 0;
        const int limit = 512 * 1024;
        var code = "using System.Text.RegularExpressions;\n" +
            $"var regex = new Regex({JsonConvert.SerializeObject(pattern)}, RegexOptions.{options}, TimeSpan.FromMilliseconds(250));\n";
        string source = JsonConvert.SerializeObject(input);
        void Guard()
        {
            if (++count > 10000 || timer.ElapsedMilliseconds > 1500)
                throw new InvalidOperationException("匹配次数超过 10,000 或用时超过 1.5 秒，请缩小输入范围。");
        }
        string result;
        if (replace)
        {
            string? special = replacement switch
            {
                "x" => "m.Value",
                "x.Trim()" => "m.Value.Trim()",
                "x.ToUpper()" => "m.Value.ToUpper()",
                "x.ToLower()" => "m.Value.ToLower()",
                _ => null
            };
            code += $"var result = regex.Replace({source}, " + (special == null ? JsonConvert.SerializeObject(replacement) : "m => " + special) + ");";
            int size = 0;
            result = regex.Replace(input, m =>
            {
                Guard();
                var value = replacement switch
                {
                    "x" => m.Value,
                    "x.Trim()" => m.Value.Trim(),
                    "x.ToUpper()" => m.Value.ToUpper(),
                    "x.ToLower()" => m.Value.ToLower(),
                    _ => m.Result(replacement)
                };
                if ((size += value.Length) > limit) throw new InvalidOperationException("替换结果过长，请减少匹配范围。");
                return value;
            });
        }
        else
        {
            code += $"var matches = regex.Matches({source});";
            var output = new StringBuilder();
            foreach (Match m in regex.Matches(input))
            {
                Guard();
                output.Append('[').Append(count - 1).Append("]  ").Append(m.Value)
                    .Append("    ·    位置 ").Append(m.Index).Append("    长度 ").AppendLine(m.Length.ToString());
                for (int i = 1; i < m.Groups.Count; i++)
                {
                    var group = m.Groups[i];
                    if (group.Success) output.Append("    ").Append(group.Name).Append(" = ").AppendLine(group.Value);
                    if (output.Length > limit) throw new InvalidOperationException("分组结果过长，请减少匹配范围。");
                }
            }
            result = output.ToString().TrimEnd();
        }
        return new(result, $"{(replace ? "替换" : "匹配")} {count:N0} 项   ·   {timer.Elapsed.TotalMilliseconds:F1} ms", null, code);
    }
}

public static class OrderTool
{
    private static readonly object Gate = new();
    private static SoftNumericalOrder New() => new("ABC", "yyyyMMdd", 7, "");

    public static ConversionResult Demo()
    {
        var series = New();
        return new(series.GetNumericalOrder() + Environment.NewLine + series.GetNumericalOrder("XYZ"), "演示序列   ·   未占用正式流水号");
    }

    public static ConversionResult Next(string path, string prefix)
    {
        if (prefix.Length > 24 || prefix.Any(char.IsControl)) throw new ArgumentException("前缀最长 24 个字符，不能包含控制字符。");
        lock (Gate)
        {
            var file = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var gate = File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var series = New();
            if (File.Exists(file))
            {
                var current = File.ReadAllText(file).Trim();
                if (!long.TryParse(current, out var value) || value < 0) throw new InvalidDataException("本地计数文件格式不正确，已停止取号。");
                series.LoadByString(current);
            }
            var number = series.GetNumericalOrder(prefix);
            var next = file + ".new";
            File.WriteAllText(next, series.ToSaveString());
            File.Move(next, file, true);
            return new(number, "前缀 + yyyyMMdd + 7 位递增序号");
        }
    }

    public static ConversionResult Measure(CancellationToken token)
    {
        var series = New();
        var clock = Stopwatch.StartNew();
        string last = "";
        for (int i = 0; i < 1_000_000; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            last = series.GetNumericalOrder("XYZ");
        }
        return new(last, $"内存测试 1,000,000 次   ·   {clock.Elapsed.TotalMilliseconds:N1} ms   ·   未占用正式流水号");
    }
}
