using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static partial class PublishedFormRunner
{
    // Operate actual installed read and write buttons against the test-only
    // variable peer. No controller or program action is ever invoked here.
    private static void DriveKuka(Form form, string target, int port)
    {
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        void Wait(Func<bool> complete, string label)
        {
            var time = Stopwatch.StartNew();
            while (!complete() && time.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(2); }
            if (!complete()) throw new TimeoutException(label);
        }
        string Value(string name) => Child<TextBox>(form, name).Text;
        bool proxy = target == "FormKuka";
        var preset = new[] { Value("textBox2"), Value("textBox3"), Value("textBox8"), Value("textBox7"), proxy ? "-" : Value("textBox5") };
        Console.WriteLine("PRESET " + string.Join("\t", preset));
        var list = proxy ? Child<DataGridView>(Child<Control>(form, "addressExampleControl"), "dataGridView1")
            .Rows.Cast<DataGridViewRow>().Where(r => !r.IsNewRow && r.Cells[0].Value != null)
            .Select(r => r.Cells[0].Value.ToString()).ToArray()
            : new[] { "$MODE_OP", "$OV_PRO", "$AXIS_ACT", "$POS_ACT", "tool_data[1]", "R1" };
        Output(string.Join(";", list));
        Set(form, "textBox1", "127.0.0.1");
        Set(form, "textBox2", port.ToString());
        Press(form, "button1");
        Wait(() => Child<Button>(form, "button2").Enabled, "KUKA connection");
        var snippet = Child<TextBox>(form, "textBox_code");
        var result = Child<TextBox>(form, "textBox4");
        void Read(string address)
        {
            result.Clear(); snippet.Clear();
            Set(form, "textBox3", address);
            Press(form, "button_read_string");
            Wait(() => snippet.Text.Length > 0, "read " + address);
            string prefix = "[" + address + "] ";
            int p = result.Text.IndexOf(prefix, StringComparison.Ordinal);
            if (p < 0) throw new InvalidOperationException("Missing original result for " + address);
            Output(result.Text.Substring(p + prefix.Length).TrimEnd('\r', '\n'));
        }
        foreach (var item in list) Read(item.Replace("[n]", "[1]"));
        Set(form, "textBox8", "R1");
        Set(form, "textBox7", "456");
        snippet.Clear();
        Press(form, "button14");
        Wait(() => snippet.Text.Length > 0, "write R1");
        Read("R1");
        Press(form, "button2");
    }
}
