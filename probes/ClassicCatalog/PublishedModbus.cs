using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Only the original form in the installed executable supplies the controls and click handlers.
// Run on an isolated STA with no saved devices and a loopback address supplied by DesktopSmoke.
internal static class PublishedModbus
{
    private static int dialogCount;
    private static T Child<T>(Control root, string name) where T : Control =>
        root.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(root) as T
            ?? root.Controls.Find(name, true).OfType<T>().FirstOrDefault()
            ?? throw new InvalidOperationException(root.Name + " lacks " + name);
    private static void Set(Control root, string name, string value)
    {
        var field = Child<Control>(root, name);
        // The original form refreshes its address history after a completed read/write.
        // Wait for the bound combo to settle and validate it before operating a button.
        var timer = Stopwatch.StartNew();
        do
        {
            if (field is ComboBox combo)
            {
                var index = combo.FindStringExact(value);
                combo.SelectedIndex = index;
            }
            field.Text = value;
            var settle = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                Thread.Sleep(2);
            } while (settle.ElapsedMilliseconds < 32);
            if (field.Text == value) return;
        } while (timer.ElapsedMilliseconds < 1500);
        throw new InvalidOperationException($"{name} set {value} but got {field.Text}");
    }
    private static void Press(Control root, string name)
    {
        var button = Child<Button>(root, name);
        if (!button.CanSelect)
        {
            for (Control parent = button; parent != null; parent = parent.Parent)
                Console.Error.WriteLine($"{parent.Name} enabled={parent.Enabled} visible={parent.Visible}");
            throw new InvalidOperationException("Inactive button " + name);
        }
        Console.Error.WriteLine(name);
        bool clicked = false;
        void Seen(object sender, EventArgs args) => clicked = true;
        button.Click += Seen;
        button.PerformClick();
        button.Click -= Seen;
        if (!clicked) throw new InvalidOperationException("Click was not delivered to " + button.Name);
        var timer = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            Thread.Sleep(1);
            if (timer.ElapsedMilliseconds > 8000) throw new TimeoutException(name);
        } while (!button.Enabled && name != "button1" && name != "button2");
    }

    public static int Run(Assembly assembly, int port, int format)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var settings = assembly.GetType("HslCommunicationDemo.Program", true).GetProperty("Settings");
        settings.SetValue(null, Activator.CreateInstance(settings.PropertyType));
        assembly.GetType("HslCommunicationDemo.FormMain", true).GetField("WriteSuccessNotShowWindow").SetValue(null, true);
        using var form = (Form)Activator.CreateInstance(assembly.GetType("HslCommunicationDemo.FormModbus", true));
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new System.Drawing.Point(-30000, -30000);
        using var messages = new System.Windows.Forms.Timer { Interval = 25 };
        messages.Tick += (_, _) =>
        {
            foreach (var dialog in Application.OpenForms.Cast<Form>().Where(f => f.GetType().Name == "FormMessageShow").ToArray())
            {
                dialogCount++;
                dialog.ShowInTaskbar = false;
                dialog.Opacity = 0;
                Console.Error.WriteLine(dialog.Text + " " + string.Join(" ", dialog.Controls.Cast<Control>().Select(c => c.Text)));
                dialog.Close();
            }
        };
        messages.Start();
        Exception failure = null;
        form.Shown += (_, _) => form.BeginInvoke(new Action(() =>
        {
            try { Drive(form, port, format); }
            catch (Exception error) { failure = error; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if (failure != null) throw failure;
        return 0;
    }

    private static void Drive(Form form, int port, int format)
    {
        var pipe = Child<Control>(form, "pipeSelectControl1");
        Set(pipe, "textBox_tcp_ip", "127.0.0.1");
        Set(pipe, "textBox_tcp_port", port.ToString());
        Set(form, "textBox15", "1");
        Child<ComboBox>(form, "comboBox1").SelectedIndex = format;
        Press(form, "button1");
        if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
            throw new InvalidOperationException("No STA message loop");
        var operations = Child<Control>(form, "userControlReadWriteOp1");
        if (!operations.Enabled) throw new InvalidOperationException("Connect failed");
        foreach (var step in ModbusUiStep.ForFormat(format))
        {
            string value;
            if (step.Type == "String")
            {
                var selector = Child<ComboBox>(operations, step.Write ? "comboBox_write_Encoding" : "comboBox_read_encoding");
                selector.SelectedIndex = step.EncodingIndex;
                if (selector.SelectedIndex != step.EncodingIndex) throw new InvalidOperationException("Encoding selection failed");
            }
            if (step.Type == "FC23")
            {
                var button = Child<Button>(form, "button_Readwrite");
                var panel = button.Parent;
                while (panel != null && !(panel is TabPage)) panel = panel.Parent;
                if (!(panel is TabPage tab)) throw new InvalidOperationException("Missing FC23 tab");
                ((TabControl)tab.Parent).SelectedTab = tab;
                Application.DoEvents();
                Set(tab, "textBox_read_address", step.Address);
                Set(tab, "textBox_write_address", step.Address);
                Set(tab, "textBox_read_length", step.Length.ToString());
                Set(tab, "textBox_write_value", step.Value);
                Press(tab, "button_Readwrite");
                value = Child<TextBox>(tab, "textBox_read_result").Lines.Last(line => !string.IsNullOrWhiteSpace(line));
            }
            else if (step.Write)
            {
                Set(operations, "textBox_write_text", step.Value);
                Set(operations, "comboBox_write_address", step.Address);
                var indicator = Child<Control>(operations, "label16");
                var before = indicator.Text;
                int dialogs = dialogCount;
                Press(operations, "button_write_" + step.Button);
                var until = Stopwatch.StartNew();
                while (indicator.Text == before && dialogCount == dialogs && until.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(2);
                }
                var status = indicator.Text;
                if (step.Reject)
                {
                    if (dialogCount != dialogs + 1 || status != before)
                        throw new InvalidOperationException("Expected rejected input: " + step.Value);
                    value = "Rejected";
                }
                else
                {
                    if (status == before || !status.EndsWith(": 0")) throw new InvalidOperationException("Write status " + status);
                    value = "OK";
                }
            }
            else
            {
                Set(operations, step.Type == "String" ? "textBox1" : "textBox5", step.Length.ToString());
                Set(operations, "comboBox_read_address", step.Address);
                var output = Child<TextBox>(operations, "textBox4");
                output.Clear();
                Press(operations, "button_read_" + step.Button);
                var until = Stopwatch.StartNew();
                while (output.Text.Length == 0 && until.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(2);
                }
                var prefix = "[" + step.Address + "] ";
                var index = output.Text.IndexOf(prefix, StringComparison.Ordinal);
                if (index < 0) throw new InvalidOperationException("Missing result: " + output.Text);
                value = output.Text.Substring(index + prefix.Length).Trim();
            }
            Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        }
        Press(form, "button2");
    }
}
