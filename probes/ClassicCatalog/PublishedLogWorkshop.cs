using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using HslCommunication.LogNet;

internal static partial class PublishedFormRunner
{
    // FormLogNet uses the process working directory for both Load and Clear.
    // Run in a unique folder in this disposable STA process, never the installed demo folder.
    private sealed class JournalFolder : IDisposable
    {
        private readonly string previous = Directory.GetCurrentDirectory();
        private readonly string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log-test-" + Guid.NewGuid().ToString("N"));

        internal JournalFolder()
        {
            if (Directory.Exists(folder)) throw new IOException("Unexpected fixture directory");
            Directory.CreateDirectory(folder);
            Directory.SetCurrentDirectory(folder);
        }
        public void Dispose()
        {
            Directory.SetCurrentDirectory(previous);
            File.Delete(Path.Combine(folder, "log.txt"));
            Directory.Delete(folder, false);
        }
    }

    private static void DriveJournal(Form form)
    {
        var work = Directory.GetCurrentDirectory();
        if (!Path.GetFileName(work).StartsWith("log-test-") ||
            !string.Equals(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\'), Path.GetDirectoryName(work), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Invalid isolated working directory");
        string path = Path.Combine(work, "log.txt");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var field = form.GetType().GetField("logNet", flags);
        ((IDisposable)field.GetValue(form))?.Dispose();
        using var log = new LogNetSingle(path) { ConsoleOutput = false };
        log.FiltrateKeyword("123");
        var before = form.GetType().GetMethod("LogNet_BeforeSaveToFile", flags);
        log.BeforeSaveToFile += (sender, args) => before.Invoke(form, new object[] { sender, args });
        field.SetValue(form, log);
        var level = Child<ComboBox>(form, "comboBox1");
        var save = Child<ComboBox>(form, "comboBox2");
        var key = Child<TextBox>(form, "textBox1");
        var text = Child<TextBox>(form, "textBox2");
        var cancel = Child<CheckBox>(form, "checkBox1");
        var bom = Child<CheckBox>(form, "checkBox_encoding_bom");
        var offset = Child<TextBox>(form, "textBox_hour_offset");
        Console.WriteLine($"PRESET {level.SelectedItem}\t{save.SelectedItem}\t{offset.Text}\t{bom.Checked}\t{cancel.Checked}\t{key.Text}\t{text.Text}");
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        string marker = null;
        int completed = 0;
        log.BeforeSaveToFile += (_, e) =>
        {
            if (e.HslMessage.Text == marker)
            {
                e.HslMessage.Cancel = true;
                Volatile.Write(ref completed, 1);
            }
        };
        void Test(string button, string keyword, string content, HslMessageDegree severity = HslMessageDegree.INFO)
        {
            key.Text = keyword;
            text.Text = content;
            level.SelectedItem = severity;
            long prior = File.Exists(path) ? new FileInfo(path).Length : 0;
            Press(form, button);
            marker = Guid.NewGuid().ToString("N");
            Volatile.Write(ref completed, 0);
            log.WriteAnyString(marker);
            var timer = Stopwatch.StartNew();
            while (true)
            {
                if (timer.ElapsedMilliseconds > 5000) throw new TimeoutException(button + " writer queue");
                Application.DoEvents();
                Thread.Sleep(5);
                if (Volatile.Read(ref completed) == 0) continue;
                try
                {
                    using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    Output((file.Length > prior).ToString());
                    break;
                }
                catch (IOException) { }
            }
        }
        Test("button1", "Modbus TCP", "采集完成");
        Test("button1", "123", "被过滤");
        cancel.Checked = true;
        Test("button1", "CANCEL", "禁止保存");
        cancel.Checked = false;
        save.SelectedItem = HslMessageDegree.WARN;
        Test("button1", "DEBUG", "低于阈值", HslMessageDegree.DEBUG);
        Test("button1", "PLC", "等待应答", HslMessageDegree.WARN);
        save.SelectedItem = HslMessageDegree.DEBUG;
        Test("button5", "", "");
        Test("button6", "", "测试批次 01");
        Test("button7", "S7", "");
        offset.Text = "2";
        Press(form, "button_hour_offset");
        Test("button1", "clock", "时间偏移", HslMessageDegree.DEBUG);
        if (!File.ReadAllText(path).Contains("采集完成") || Path.GetFullPath("log.txt") != path)
            throw new InvalidOperationException("Fixture missing");
        Press(form, "button3");
        Output(Child<TextBox>(form, "textBox3").Text);
        Output(File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }).ToString());
        Output(log.GetDropLogCount().ToString());
        Press(form, "button4");
        Output(new FileInfo(path).Length.ToString());
        bom.Checked = false;
        Test("button1", "plain", "UTF8");
        Output(File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }).ToString());
    }
}
