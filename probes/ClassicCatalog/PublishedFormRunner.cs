using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Only the original form in the installed executable supplies the controls and click handlers.
// Run on an isolated STA with no saved devices and a loopback address supplied by DesktopSmoke.
internal static partial class PublishedFormRunner
{
    private static int dialogCount;
    private static T Child<T>(Control root, string name) where T : Control
    {
        // Siemens type-specific forms inherit the connection controls as private
        // fields. Nested tabs also contain unrelated buttons named button1.
        for (var type = root.GetType(); type != null && typeof(Control).IsAssignableFrom(type); type = type.BaseType)
        {
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.NonPublic | BindingFlags.Public);
            if (field?.GetValue(root) is T item) return item;
        }
        var matches = root.Controls.Find(name, true).OfType<T>().ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidOperationException($"{root.Name}: found {matches.Length} controls named {name}");
    }


    // Only read numeric protocol settings from fresh form constructors. Never
    // call LoadXmlParameter or copy IPs, machine COM names or credentials.
    public static void Defaults(Type type, string flags)
    {
        using var form = (Form)Activator.CreateInstance(type);
        string key = type.Name;
        string port, station = "-", baud = "-", data = "-", stop = "-", parity = "-";
        if (key == "FormSiemensMPI")
        {
            // The original has no TCP port. Verify parity separately after the Load event.
            port = "-";
            baud = Child<TextBox>(form, "textBox2").Text;
            data = Child<TextBox>(form, "textBox16").Text;
            stop = Child<TextBox>(form, "textBox17").Text;
        }
        else if (key == "FormAllenBrandlyBrowser" || key == "FormSiemensWebApi" || key == "FormDcsNanJingAuto" || key == "FormFanucRobot" || key == "FormEstunTcp" || key == "FormMelsecCipNet")
            port = Child<TextBox>(form, "textBox2").Text;
        else
        {
            var pipe = Child<Control>(form, "pipeSelectControl1");
            string Option(string name) => pipe.GetType().GetProperty(name).GetValue(pipe).ToString();
            port = Option(flags.Contains("U") ? "UdpPortText" : "TcpPortText");
            if (flags.Contains("C"))
            {
                baud = Option("SerialBaudRate");
                data = Option("SerialDataBits");
                stop = Option("SerialStopBits");
                parity = Option("SerialParity");
            }
        }
        if (flags.Contains("S"))
        {
            string field;
            switch (key)
            {
                case "FormRkcTemperatureController":
                case "FormOmronHostLinkCMode":
                case "FormOmronHostLinkCModeOverTcp":
                case "FormOmronHostLinkOverTcp": field = "textBox1"; break;
                case "FormKeyenceNanoSerial":
                case "FormKeyenceNanoSerialOverTcp": field = "textBox3"; break;
                case "FormDAM3601":
                case "FormYuDianAIBus":
                case "FormDigitronCPL":
                case "FormEstunTcp":
                case "FormXinJEInternalTcp":
                case "FormOmronHostLink": field = "textBox_station"; break;
                default: field = "textBox15"; break;
            }
            station = Child<TextBox>(form, field).Text;
        }
        if (port != "-" && !ushort.TryParse(port, out _) || (station != "-" && !byte.TryParse(station, out _)) ||
            (baud != "-" && (!int.TryParse(baud, out _) || !byte.TryParse(data, out _) ||
                (stop != "1" && stop != "1.5" && stop != "2"))))
            throw new InvalidOperationException($"Invalid published defaults for {key}");
        Console.WriteLine($"DEFAULT {key}\t{port}\t{station}\t{baud}\t{data}\t{stop}\t{parity}");
    }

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

    public static int Run(Assembly assembly, int port, int format, string target = "FormModbus", bool display = false, bool timed = false, bool electrical = false, bool preferences = false)
    {
        if (target is not ("FormAllenBrandlyBrowser" or "FormRedisClient" or "FormRedisMain" or "FormRedisSubscribe" or "FormRedisCopy" or "FormKnx" or "FormKuka" or "FormKukaTcp" or "FormSiemensWebApi" or "FormOrientalMotorCip" or "FormLogNet" or "FormLogRender" or "FormShineInLight" or "FormEcFanMachine" or "FormVibrationSensorClient" or "FormDAM3601" or "FourierTransform" or "FourierFilter" or "FormPid" or "FormHttpClient" or "FormHttpServer" or "FormSecsGem" or "FormSecsHsmsServer" or "FormOpenProtocol" or "FormOpenProtocolServer" or "FormModbus" or "FormKeyenceSR2000" or "FormKeyenceDLEN1" or "FormSickBarCode" or "FormToledoTcpServer") && !DeviceUiStep.Devices.ContainsKey(target))
            throw new ArgumentException("Unknown test form");
        Console.OutputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var settings = assembly.GetType("HslCommunicationDemo.Program", true).GetProperty("Settings");
        settings.SetValue(null, Activator.CreateInstance(settings.PropertyType));
        assembly.GetType("HslCommunicationDemo.FormMain", true).GetField("WriteSuccessNotShowWindow").SetValue(null, true);
        var ns = target switch
        {
            "FourierTransform" or "FourierFilter" or "FormPid" => "HslCommunicationDemo.Algorithms",
            "FormRedisMain" => "HslRedisDesktop",
            "FormRedisCopy" => "HslCommunicationDemo.Redis",
            "FormKnx" => "HslCommunicationDemo.PLC",
            "FormSecsHsmsServer" => "HslCommunicationDemo.PLC.Secs",
            "FormLogRender" => "HslCommunicationDemo.DemoControl",
            "FormShineInLight" => "HslCommunicationDemo.Light",
            "FormEcFanMachine" => "HslCommunicationDemo.Instrument",
            "FormSickBarCode" => "HslCommunicationDemo.BarCode",
            "FormToledoTcpServer" => "HslCommunicationDemo.Toledo",
            "FormFanucRobot" => "HslCommunicationDemo.Robot",
            "FormOmronHostLink" or "FormOmronHostLinkOverTcp" => "HslCommunicationDemo.PLC.Omron",
            "FormCimonHmiProtocol" => "HslCommunicationDemo.PLC.Cimon",
            "FormWeConModbusRtu" => "HslCommunicationDemo.PLC.WeCon",
            "FormInvtModbusRtu" => "HslCommunicationDemo.PLC.Invt",
            _ => "HslCommunicationDemo"
        };
        using var logFolder = target == "FormLogNet" ? new JournalFolder() : null;
        using var journal = target == "FormLogRender" ? new HslCommunication.LogNet.LogNetSingle("") { ConsoleOutput = false } : null;
        if (target == "FormRedisMain" && System.IO.File.Exists(System.IO.Path.Combine(Application.StartupPath, "redisConnect.txt")))
            throw new InvalidOperationException("Redis browser checks require an empty test profile");
        var formType = assembly.GetType(ns + "." + target, true);
        using var form = (Form)(journal == null ? Activator.CreateInstance(formType) : Activator.CreateInstance(formType, journal));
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
                var message = dialog.Controls.Find("label1", true).FirstOrDefault()?.Text ?? dialog.Text;
                Console.Error.WriteLine(message);
                dialog.Close();
            }
        };
        messages.Start();
        Exception failure = null;
        form.Shown += (_, _) => form.BeginInvoke(new Action(() =>
        {
            try { Drive(form, port, format, target, display, timed, electrical, preferences); }
            catch (Exception error) { failure = error; }
            finally { form.Close(); }
        }));
        Application.Run(form);
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return 0;
    }

    private static void DriveSiemensApi(Form form, int port)
    {
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        var web = Child<Control>(form, "webApiControl");
        var code = Child<TextBox>(web, "textBox_code");
        var results = Child<TextBox>(web, "textBox10");
        void RunButton(string name)
        {
            code.Text = "";
            Press(web, name);
            var timer = Stopwatch.StartNew();
            while (code.Text.Length == 0 && timer.ElapsedMilliseconds < 4500) { Application.DoEvents(); Thread.Sleep(2); }
            if (code.Text.Length == 0) throw new TimeoutException("Missing reply from " + name);
        }
        Console.WriteLine($"PRESET {Child<TextBox>(form, "textBox2").Text}\t{Child<TextBox>(web, "textBox6").Text}\t{Child<TextBox>(web, "textBox8").Text}");
        var device = (HslCommunication.Profinet.Siemens.SiemensWebApi)form.GetType()
            .GetField("siemensTcpNet", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
        // No plant connection. Both clients use the same disposable loopback HTTP peer and empty credentials.
        device.UseHttps = false;
        Set(form, "textBox1", "127.0.0.1");
        Set(form, "textBox2", port.ToString());
        Child<TextBox>(form, "textBox15").Clear();
        Child<TextBox>(form, "textBox16").Clear();
        Press(form, "button1");
        if (!Child<Button>(form, "button2").Enabled) throw new InvalidOperationException("Original API login did not complete.");
        RunButton("button25");
        Output(results.Text);
        Set(web, "textBox6", "\"全局DB\".Static_14;\"全局DB\".Static_18;\"全局DB\".温度;\"全局DB\".标志;\"全局DB\".产品名");
        RunButton("button3");
        Output(results.Text);
        RunButton("button4");
        RunButton("button5");
        Set(web, "textBox8", "\"全局DB\".时钟");
        RunButton("button7");
        var clock = Child<TextBox>(web, "textBox7");
        Output(DateTime.Parse(clock.Text).ToString("yyyy-MM-dd HH:mm:ss"));
        Set(web, "textBox7", "2024-02-29 23:59:58.678");
        RunButton("button8");
        clock.Clear();
        RunButton("button7");
        Output(DateTime.Parse(clock.Text).ToString("yyyy-MM-dd HH:mm:ss"));
        Press(form, "button2");
    }

    private static void DriveReceiver(Form form, string target, int port)
    {
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        void WaitFor(Func<bool> ready)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(2); }
            if (!ready()) throw new TimeoutException("No receiving event in " + target);
        }

        if (target == "FormToledoTcpServer")
        {
            Console.WriteLine($"PRESET {Child<TextBox>(form, "textBox2").Text}\t{Child<TextBox>(form, "textBox_serialPort").Text}\t{Child<TextBox>(form, "textBox4").Text}");
            var server = (HslCommunication.Profinet.Toledo.ToledoTcpServer)form.GetType()
                .GetField("toledoTcpServer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
            server.LocalAddress = System.Net.IPAddress.Loopback;
            Set(form, "textBox2", port.ToString());
            Press(form, "button1");
            if (!server.IsStarted) throw new InvalidOperationException("Toledo start");
            byte[] data = new byte[] { 2, 36, 49, 32, 48, 48, 49, 50, 51, 52, 48, 48, 48, 48, 55, 53, 13, 38 };
            var hex = Child<TextBox>(form, "textBox1");
            using var client = new System.Net.Sockets.TcpClient("127.0.0.1", port);
            client.GetStream().Write(data, 0, data.Length);
            WaitFor(() => hex.Text.Length > 0);
            Output(hex.Text);
            Output(Child<TextBox>(form, "textBox3").Text);
            var fields = Child<Control>(form, "toledoDataControl1");
            Output(Child<TextBox>(fields, "textBox1").Text);
            Output(Child<TextBox>(fields, "textBox2").Text);
            Output(Child<Label>(fields, "label10").Text);
            var json = Child<TextBox>(form, "textBox6").Text;
            Output(json.Substring(json.IndexOf('{')));
            Press(form, "button2");
            return;
        }

        Console.WriteLine($"PRESET {Child<TextBox>(form, "textBox2").Text}\t{Child<TextBox>(form, "textBox3").Text}\t{Child<TextBox>(form, "textBox4").Text}");
        // The stock start button binds all interfaces. Attach the installed form's real
        // receive handler to a loopback-only HSL listener so nothing is exposed on the LAN.
        var method = form.GetType().GetMethod("TcpServer_OnReceivedBarCode", BindingFlags.Instance | BindingFlags.NonPublic);
        var listener = new HslCommunication.Profinet.Sick.SickIcrTcpServer { LocalAddress = System.Net.IPAddress.Loopback };
        listener.OnReceivedBarCode += (HslCommunication.Profinet.Sick.SickIcrTcpServer.ReceivedBarCodeDelegate)
            Delegate.CreateDelegate(typeof(HslCommunication.Profinet.Sick.SickIcrTcpServer.ReceivedBarCodeDelegate), form, method);
        var log = Child<TextBox>(form, "textBox1");
        var packet = Encoding.ASCII.GetBytes("\u0002XBR-26_0042\u0003");
        foreach (bool tcp in new[] { true, false })
        {
            log.Clear();
            try
            {
                if (!tcp)
                {
                    // UDP reservations are independent of the TCP dynamic range on Windows.
                    using var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                    port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint).Port;
                }
                listener.ServerStart(port, tcp);
                if (tcp)
                {
                    using var client = new System.Net.Sockets.TcpClient("127.0.0.1", port);
                    client.GetStream().Write(packet, 0, packet.Length);
                    WaitFor(() => log.Text.Contains("BarCode["));
                }
                else
                {
                    using var client = new System.Net.Sockets.UdpClient();
                    client.Send(packet, packet.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
                    WaitFor(() => log.Text.Contains("BarCode["));
                }
                Output(log.Text.Split(new[] { "BarCode[" }, StringSplitOptions.None).Last().Split(']')[0]);
            }
            finally { listener.ServerClose(); }
        }
    }

    private static void DriveReader(Form form, string target, int port)
    {
        bool sensor = target == "FormKeyenceDLEN1";
        var input = Child<TextBox>(form, "textBox3");
        Console.WriteLine($"PRESET {Child<TextBox>(form, "textBox2").Text}\t{input.Text}");
        Set(form, "textBox_ip", "127.0.0.1");
        Set(form, "textBox2", port.ToString());
        Press(form, "button1");
        var wait = Stopwatch.StartNew();
        while (!Child<Control>(form, "panel2").Enabled && wait.ElapsedMilliseconds < 4000) { Application.DoEvents(); Thread.Sleep(2); }
        if (!Child<Control>(form, "panel2").Enabled) throw new InvalidOperationException("Reader connect failed");

        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        if (sensor)
        {
            foreach (string command in new[] { input.Text, "SW,02,010,-0000123", "SR 02 010", "SR,00,000" })
            {
                var result = Child<TextBox>(form, "textBox_result");
                result.Clear();
                Set(form, "textBox3", command);
                Press(form, "button_read_string");
                if (string.IsNullOrWhiteSpace(result.Text)) throw new InvalidOperationException("Missing value " + command);
                Output(string.Join("\n", result.Lines));
            }
        }
        else
        {
            var result = Child<TextBox>(form, "textBox4");
            foreach (var action in new (string Button, string Label)[]
            {
                ("button_read_string", "KEYENCE"), ("button3", "ReadBarcode"), ("button7", "ReadVersion"),
                ("button8", "ReadCommandState"), ("button9", "ReadErrorState"), ("button10", "ReadRecord"),
                ("button5", ""), ("button6", ""), ("button11", ""), ("button12", ""), ("button4", ""),
                ("button10", "ReadRecord")
            })
            {
                result.Clear();
                Press(form, action.Button);
                if (action.Label == "")
                {
                    var source = Child<TextBox>(form, "textBox_code").Text;
                    var method = source.Split(new[] { "keyence." }, StringSplitOptions.None).Last().Split('(')[0].Trim();
                    if (string.IsNullOrWhiteSpace(method) || !source.Contains("keyence.")) throw new InvalidOperationException("No method for " + action.Button);
                    Output(method);
                    continue;
                }
                var marker = "[" + action.Label + "] ";
                var start = result.Text.IndexOf(marker, StringComparison.Ordinal);
                if (start < 0) throw new InvalidOperationException(action.Button + " missing result label: " + result.Text);
                Output(result.Text.Substring(start + marker.Length).Trim());
            }
        }
        Press(form, "button2");
    }

    private static void DriveOpenProtocol(Form form, bool server, int port)
    {
        string TextOf(string name) => Child<TextBox>(form, "textBox_" + name).Text;
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        string Fields() => string.Join("\n", Child<TextBox>(form, "textBox_dataField").Lines);
        string Parameters()
        {
            string mid = TextOf("mid");
            string data = Fields();
            if (mid == "82" && DateTime.TryParseExact(data, "yyyy-MM-dd:HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)) data = "{clock}";
            return string.Join(":", mid, TextOf("revision"), TextOf("stationID"), TextOf("spindleID"), data);
        }
        var tree = Child<TreeView>(form, "treeView1");
        var items = tree.Nodes.Cast<TreeNode>().SelectMany(group => group.Nodes.Cast<TreeNode>()).ToArray();
        void Templates()
        {
            foreach (var item in items)
            {
                tree.SelectedNode = item;
                Output(Parameters());
            }
        }
        if (server)
        {
            Console.WriteLine("PRESET " + TextOf("port") + "\t" + Parameters());
            Templates();
            return; // Do not start a reference server on all network interfaces.
        }
        var pipe = Child<Control>(form, "pipeSelectControl1");
        Child<ComboBox>(pipe, "comboBox_pipe_select").SelectedIndex = 0;
        Console.WriteLine("PRESET " + string.Join("\t", Child<TextBox>(pipe, "textBox_tcp_port").Text, Parameters(),
            TextOf("revison_connect"), Child<CheckBox>(form, "checkBox1").Checked.ToString(), Child<CheckBox>(form, "checkBox2").Checked.ToString()));
        Set(pipe, "textBox_tcp_ip", "127.0.0.1");
        Set(pipe, "textBox_tcp_port", port.ToString());
        if (pipe.GetType().GetProperty("SettingPipe").GetValue(pipe).ToString() != "TcpPipe" ||
            Child<TextBox>(pipe, "textBox_tcp_ip").Text != "127.0.0.1") throw new InvalidOperationException("Loopback required");
        Press(form, "button1");
        if (!Child<Control>(form, "panel2").Enabled) throw new InvalidOperationException("Open Protocol connect failed");
        Templates();
        foreach (var key in new[] { "0010", "0030" })
        {
            tree.SelectedNode = items.Single(n => n.Text.Contains("MID " + key));
            if (int.Parse(TextOf("mid")) != int.Parse(key)) throw new InvalidOperationException("Wrong template " + key);
            Press(form, "button_read_string");
            string text = TextOf("read_content");
            string expected = key == "0010" ? "001002" : "0102";
            if (!text.Contains(expected)) throw new InvalidOperationException("Parameter list not rendered: " + text);
            Output(expected);
        }
        Child<TabControl>(form, "tabControl2").SelectedIndex = 2;
        void Alarm(string button)
        {
            var item = Child<Button>(form, button);
            if (!item.CanSelect) throw new InvalidOperationException("Alarm action disabled: " + button);
            item.PerformClick();
            Application.DoEvents();
        }
        Alarm("button_alarm_subscribe");
        Alarm("button_alarm_unsubscribe");
        Press(form, "button2");
    }

    private static void DriveSecs(Form form, bool server, int port)
    {
        string Field(string name) => Child<TextBox>(form, "textBox_" + name).Text;
        string encoding = Child<ComboBox>(form, "comboBox1").SelectedIndex.ToString();
        string[] preset = server
            ? new[] { Field("port"), Field("device_id"), encoding, Field("online_max") }
            : new[] { Field("port"), Field("deviceID"), encoding, Child<CheckBox>(form, "checkBox2").Checked.ToString(),
                Child<CheckBox>(form, "checkBox_autoBackS1F1").Checked.ToString() };
        Console.WriteLine("PRESET " + string.Join("\t", preset));
        void Output(string data) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(data)));
        var tree = Child<TreeView>(form, "treeView1");
        foreach (TreeNode group in tree.Nodes)
            foreach (TreeNode node in group.Nodes)
            {
                var element = (System.Xml.Linq.XElement)node.Tag.GetType().GetMethod("ToXElement").Invoke(node.Tag, null);
                Output(element.ToString(System.Xml.Linq.SaveOptions.DisableFormatting));
            }

        if (server) return; // The installed equipment form listens on all interfaces.
        Set(form, "textBox_ip", "127.0.0.1");
        Set(form, "textBox_port", port.ToString());
        if (Field("ip") != "127.0.0.1") throw new InvalidOperationException("Loopback required");
        Press(form, "button1");
        var tabs = Child<TabControl>(form, "tabControl1");
        foreach (string command in new[] { "S1F1", "s1f11", "s1f13", "s1f15", "s1f17", "s2f13" })
        {
            tabs.SelectedIndex = command == "s2f13" ? 2 : 1;
            Child<TextBox>(form, "textBox_s1").Clear();
            Press(form, "button_" + command);
            var result = Field("s1");
            if (result.Length == 0) throw new InvalidOperationException("Missing result for " + command);
            Output(result);
        }
        Child<TabControl>(form, "tabControl_buttom").SelectedIndex = 1;
        foreach (string command in new[] { "select", "linktest", "separate" })
            Press(form, "button_control_" + command);
        Press(form, "button2");
    }

    private static void DriveHttp(Form form, bool server, int port)
    {
        bool Flag(string name) => Child<CheckBox>(form, name).Checked;
        string TextOf(string name) => Child<Control>(form, name).Text;
        void Value(string text) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
        if (server)
        {
            Console.WriteLine("PRESET " + string.Join("\t", TextOf("textBox2"), Flag("checkBox_IsCrossDomain").ToString(),
                TextOf("textBox_api"), TextOf("comboBox1"), Flag("checkBox_show_header").ToString(), Flag("checkBox_show_body").ToString()));
            Value(TextOf("textBox_body"));
            return; // Start(int) in this form requests a wildcard URL prefix.
        }
        var methods = Child<ComboBox>(form, "comboBox1");
        var media = Child<ComboBox>(form, "comboBox2");
        var body = Child<TextBox>(form, "textBox_body");
        var noRecord = Child<CheckBox>(form, "checkBox_no_record");
        Console.WriteLine("PRESET " + string.Join("\t", TextOf("textBox1"), TextOf("textBox2"),
            Flag("checkBox1").ToString(), Flag("checkBox2").ToString(), TextOf("textBox9"),
            methods.SelectedIndex.ToString(), string.Join(",", methods.Items.Cast<object>()),
            media.Text, string.Join(",", media.Items.Cast<object>()),
            Child<RadioButton>(form, "radioButton_body_string").Checked.ToString(), noRecord.Checked.ToString(),
            TextOf("textBox_timeout")));
        Set(form, "textBox1", "127.0.0.1");
        Set(form, "textBox2", port.ToString());
        if (TextOf("textBox1") != "127.0.0.1" || Flag("checkBox1")) throw new InvalidOperationException("Expect HTTP loopback");
        noRecord.Checked = true;
        Press(form, "button1");
        var editor = Child<TabControl>(form, "tabControl2");
        var timer = Stopwatch.StartNew();
        while (editor.SelectedIndex != 1 && timer.ElapsedMilliseconds < 10000) { Application.DoEvents(); Thread.Sleep(5); }
        if (editor.SelectedIndex != 1) throw new TimeoutException("Reference HSL /Apis");
        var headers = Child<DataGridView>(form, "dataGridView_header");
        headers.Rows.Clear();
        headers.Rows.Add(true, "X-Fixture", "Bench-07", "workcell");
        headers.Rows.Add(false, "X-Omit", "ignored", "");
        var formData = Child<DataGridView>(form, "dataGridView1");
        formData.Rows.Clear();
        formData.Rows.Add("a", "value 1", "");
        formData.Rows.Add("b", "x&y", "");
        void Request(int method, string path, string payload, string type = "string")
        {
            if (!noRecord.Checked) throw new InvalidOperationException("Fixture history not disabled");
            methods.SelectedIndex = method;
            Set(form, "textBox9", path);
            Child<RadioButton>(form, "radioButton_body_" + type).PerformClick();
            body.Text = payload;
            Child<RichTextBox>(form, "richTextBox1").Clear();
            Press(form, "button_request");
            Value(TextOf("richTextBox1"));
        }
        Request(0, "GetHslCommunication", "{\"id\":41}");
        Request(1, "/GetTest", "{\"id\":34}");
        Request(2, "/PutHslCommunication", "{\"id\":17}");
        Request(1, "/ReadDatabaseAsync", "{\"abc\":\"106\"}");
        Request(0, "/GetA", "");
        Request(1, "/Submit", "{\"name\":\"工位 A\"}");
        Request(1, "/Submit", "", "urlencoded");
        Request(3, "/GetA", "", "none");
        Request(0, "/GetA?fixed=1", "{\"other\":2}");
        Request(0, "/Values", "{\"ids\":[1,2,3]}");
        Press(form, "button2");
    }

    private static void DriveLogRender(Form form)
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = form.GetType();
        type.GetProperty("ShowLog").SetValue(form, true);
        var log = (HslCommunication.LogNet.LogNetSingle)type.GetField("logNet", flags).GetValue(form);
        using var file = new MemoryStream();
        using var writer = new StreamWriter(file, Encoding.UTF8, 1024, true) { AutoFlush = true };
        type.GetField("logOutputFileName", flags).SetValue(form, "memory.log");
        type.GetField("logStreamWrite", flags).SetValue(form, writer);
        var input = Child<TextBox>(form, "textBox2");
        var display = Child<TextBox>(form, "textBox1");
        var degree = Child<ComboBox>(form, "comboBox1");
        var pause = Child<CheckBox>(form, "checkBox_stop_render");
        Console.WriteLine($"PRESET {degree.SelectedItem}\t{pause.Checked}");
        string last = "";
        log.BeforeSaveToFile += (_, e) => Volatile.Write(ref last, e.HslMessage.Text);
        HslCommunication.LogNet.HslMessageDegree Level(string name) => (HslCommunication.LogNet.HslMessageDegree)Enum.Parse(typeof(HslCommunication.LogNet.HslMessageDegree), name);
        foreach (var step in DeviceUiStep.JournalCases())
        {
            display.Clear();
            degree.SelectedItem = Level(step.Threshold);
            pause.Checked = step.Pause;
            input.Text = step.Pattern;
            Press(form, "button_regex_filter");
            log.RecordMessage(Level(step.Level), "fixture", step.Event);
            var time = Stopwatch.StartNew();
            while (Volatile.Read(ref last) != step.Event && time.ElapsedMilliseconds < 3000) { Application.DoEvents(); Thread.Sleep(3); }
            if (Volatile.Read(ref last) != step.Event) throw new TimeoutException("HSL log event " + step.Event);
            var stored = Encoding.UTF8.GetString(file.ToArray()).Contains(step.Event);
            var result = $"{step.Event}|{display.Text.Contains(step.Event)}|{stored}";
            Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(result)));
        }
    }

    private static void DriveField(Form form, string target, int port)
    {
        string TextOf(string name) => Child<Control>(form, name).Text;
        string Input(int n) => TextOf("textBox" + n);
        void Save(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        void Preset(params string[] values) => Console.WriteLine("PRESET " + string.Join("\t", values));
        void Until(Func<bool> ready, string name)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.ElapsedMilliseconds < 9000) { Application.DoEvents(); Thread.Sleep(2); }
            if (!ready()) throw new TimeoutException(name);
        }
        if (target == "FormVibrationSensorClient")
        {
            Preset(Input(2), Input(5), Input(3));
            Set(form, "textBox1", "127.0.0.1");
            Set(form, "textBox2", port.ToString());
            Press(form, "button1");
            try
            {
                Press(form, "button3");
                Until(() => Input(15) != "0", "Sensor status");
                foreach (int id in new[] { 4, 6, 7, 11, 10, 9, 14, 13, 12, 16, 15 }) Save(Input(id));
                Set(form, "textBox3", "7");
                Press(form, "button6");
                Press(form, "button5");
                Until(() => Input(20) == "4096", "4096 actual values");
                foreach (int id in new[] { 19, 18, 17, 20 }) Save(Input(id));
            }
            finally { if (Child<Button>(form, "button2").Enabled) Press(form, "button2"); }
            return;
        }

        var pipe = Child<Control>(form, "pipeSelectControl1");
        string Option(string name) => pipe.GetType().GetProperty(name).GetValue(pipe).ToString();
        string[] settings = { Option("TcpPortText"), Option("SerialBaudRate"), Option("SerialDataBits"), Option("SerialStopBits"), Option("SerialParity") };
        if (target == "FormShineInLight")
        {
            Preset(settings.Concat(new[]{Input(15),Input(14),Input(13),Input(11),Input(10),Input(9),
                Child<RadioButton>(form,"radioButton1").Checked.ToString(),Child<RadioButton>(form,"radioButton5").Checked.ToString()}).ToArray());
            // SerialBase.Open owns a COM-only transport. Supply an explicit open
            // loopback pipe to the original read/write handlers without opening COM.
            var tcp = new HslCommunication.Core.Pipe.PipeTcpNet("127.0.0.1", port) { IsPersistentConnection = true, ReceiveTimeOut = 3000 };
            using var light = new HslCommunication.Instrument.Light.ShineInLightSourceController { CommunicationPipe = tcp };
            if (!tcp.OpenCommunication().IsSuccess || light.CommunicationPipe != tcp) throw new InvalidOperationException("Light transport");
            try
            {
                form.GetType().GetField("lightSourceController", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(form, light);
                Child<Control>(form, "panel2").Enabled = true;
                void Read()
                {
                    Press(form, "button3");
                    foreach (int id in new[] { 1, 3, 4, 5, 6, 7, 8 }) Save(Input(id));
                }
                Read();
                Child<RadioButton>(form, "radioButton3").Checked = true;
                Child<RadioButton>(form, "radioButton9").Checked = true;
                Set(form, "textBox14", "187");
                Set(form, "textBox13", "3");
                Set(form, "textBox11", "5");
                Set(form, "textBox10", "12");
                Press(form, "button4");
                Read();
            }
            finally { tcp.CloseCommunication(); }
            return;
        }
        Preset(settings.Concat(new[]{TextOf("textBox_station"),Input(1),Input(2),
            Child<RadioButton>(form,"radioButton_run_true").Checked.ToString(),Child<RadioButton>(form,"radioButton4").Checked.ToString()}).ToArray());
        Child<ComboBox>(pipe, "comboBox_pipe_select").SelectedIndex = 0;
        Set(pipe, "textBox_tcp_ip", "127.0.0.1");
        Set(pipe, "textBox_tcp_port", port.ToString());
        if (pipe.GetType().GetProperty("SettingPipe").GetValue(pipe).ToString() != "TcpPipe" ||
            Child<Control>(pipe, "textBox_tcp_ip").Text != "127.0.0.1") throw new InvalidOperationException("Fan tunnel");
        Press(form, "button1");
        try
        {
            foreach (var item in new[] { new[] { 4, 1200 }, new[] { 6, 300 }, new[] { 7, 3000 } })
            {
                Child<Control>(form, "textBox_result").Text = "";
                Press(form, "button" + item[0]);
                string raw = TextOf("textBox_result");
                if (!raw.Contains(item[1].ToString())) throw new InvalidOperationException("Speed result: " + raw);
                Save(item[1].ToString());
            }
            Set(form, "textBox1", "930");
            Press(form, "button3");
            Save(Input(3));
            Press(form, "button5");
            Press(form, "button4");
            if (!TextOf("textBox_result").Contains("1200")) throw new InvalidOperationException("Station switch");
        }
        finally { if (Child<Button>(form, "button2").Enabled) Press(form, "button2"); }
    }

    private static void DriveSignals(Form form, string target)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        string Input(string name) => Child<TextBox>(form, name).Text;
        void Output(float[] points)
        {
            byte[] data = new byte[points.Length * sizeof(float)];
            Buffer.BlockCopy(points, 0, data, 0, data.Length);
            Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Convert.ToBase64String(data))));
        }
        float[] Curve(string name, string key)
        {
            var chart = Child<Control>(form, name);
            var series = chart.GetType().GetMethod("GetCurveItem").Invoke(chart, new object[] { key });
            if (series == null) throw new InvalidOperationException("Missing curve " + name + " " + key);
            var data = (float[])series.GetType().GetField("Data", flags).GetValue(series);
            return data.ToArray();
        }
        if (target == "FormPid")
        {
            var timer = (System.Windows.Forms.Timer)form.GetType().GetField("timer", flags).GetValue(form);
            timer.Stop();
            var tick = form.GetType().GetMethod("Timer_Tick", flags);
            var pid = (HslCommunication.Algorithms.PID.PIDHelper)form.GetType().GetField("pIDHelper", flags).GetValue(form);
            var initial = Enumerable.Range(1, 5).Select(i => Input("textBox" + i))
                .Concat(new[] { timer.Interval.ToString(), pid.Kp.ToString(), pid.Ki.ToString(), pid.Kd.ToString(), pid.DeadBand.ToString(), pid.SetValue.ToString() });
            Console.WriteLine("PRESET " + string.Join("\t", initial));
            Press(form, "button2");
            var history = new System.Collections.Generic.List<float>();
            foreach (string goal in new[] { "100", "40.5" })
            {
                Set(form, "textBox5", goal);
                Press(form, "button1");
                for (int i = 0; i < 64; i++) tick.Invoke(form, new object[] { timer, EventArgs.Empty });
                // The original only retains the most recent 100 samples.
                var points = Curve("userCurve1", "Pid");
                if (points.Length < 64) throw new InvalidOperationException("PID curve samples " + points.Length);
                history.AddRange(points.Skip(points.Length - 64));
            }
            Output(history.ToArray());
            timer.Dispose();
            return;
        }
        if (target == "FourierFilter")
        {
            Console.WriteLine("PRESET " + Input("textBox1"));
            float[] Fetch(string name) => (float[])form.GetType().GetField(name, flags).GetValue(form);
            Output(Fetch("values"));
            Output(Fetch("filters"));
            Set(form, "textBox1", "0.03");
            Press(form, "button2");
            Output(Fetch("filters"));
            return;
        }
        Console.WriteLine("PRESET " + string.Join("\t", Enumerable.Range(1, 3).Select(i => Input("textBox_curve" + i))));
        for (int i = 0; i < 3; i++)
        {
            string input = "userCurve" + new[] { 1, 4, 6 }[i];
            string spectrum = "userCurve" + new[] { 2, 3, 5 }[i];
            Output(Curve(input, "A"));
            Output(Curve(spectrum, "A"));
            Set(form, "textBox_curve" + (i + 1), "0.02");
            // HslButton is a custom control. Dispatch its Click event, including the stock handler.
            var button = Child<Control>(form, "userButton" + (6 - i));
            bool received = false;
            button.Click += (_, _) => received = true;
            typeof(Control).GetMethod("OnClick", flags).Invoke(button, new object[] { EventArgs.Empty });
            if (!received) throw new InvalidOperationException("No click on " + button.Name);
            Output(Curve(input, "滤波数据"));
        }
    }

    private static void Drive(Form form, int port, int format, string target, bool display, bool timed, bool electrical, bool preferences)
    {
        if (target == "FormOrientalMotorCip") { DriveMotor(form); return; }
        if (target == "FormLogNet") { DriveJournal(form); return; }
        if (target == "FormLogRender") { DriveLogRender(form); return; }
        if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (target is "FormRedisClient" or "FormRedisMain" or "FormRedisSubscribe" or "FormRedisCopy") { DriveRedis(form, target, port); return; }
        if (target == "FormAllenBrandlyBrowser") { DriveCipBrowser(form, port); return; }
        if (target == "FormKnx") { DriveKnx(form, port); return; }
        if (target is "FormKuka" or "FormKukaTcp") { DriveKuka(form, target, port); return; }
        if (target == "FormSiemensWebApi") { DriveSiemensApi(form, port); return; }
        if (target is "FormShineInLight" or "FormEcFanMachine" or "FormVibrationSensorClient") { DriveField(form, target, port); return; }
        if (target is "FourierTransform" or "FourierFilter" or "FormPid") { DriveSignals(form, target); return; }
        if (target is "FormHttpClient" or "FormHttpServer") { DriveHttp(form, target == "FormHttpServer", port); return; }
        if (target is "FormSecsGem" or "FormSecsHsmsServer") { DriveSecs(form, target.EndsWith("Server"), port); return; }
        if (target is "FormOpenProtocol" or "FormOpenProtocolServer") { DriveOpenProtocol(form, target.EndsWith("Server"), port); return; }
        if (target is "FormSickBarCode" or "FormToledoTcpServer") { DriveReceiver(form, target, port); return; }
        if (target is "FormKeyenceSR2000" or "FormKeyenceDLEN1") { DriveReader(form, target, port); return; }
        if (target == "FormSiemensMPI") SetupMpi(form, port);
        else if (target == "FormMelsecCipNet" || target == "FormFanucRobot" || target == "FormDcsNanJingAuto")
        {
            Set(form, target is "FormFanucRobot" or "FormDcsNanJingAuto" ? "textBox1" : "textBox_ip", "127.0.0.1");
            Set(form, "textBox2", port.ToString());
        }
        else
        {
            var pipe = Child<Control>(form, "pipeSelectControl1");
            bool udp = target == "FormMelsecUdp" || target == "FormMelsecAsciiUdp" || target == "FormOmronUdp" || target == "FormYASKAWAMemobusUdpNet";
            // Serial protocols are run through the original TCP pipe. Never
            // open, probe, or send data to the physical COM device.
            var transport = udp ? "udp" : "tcp";
            Child<ComboBox>(pipe, "comboBox_pipe_select").SelectedIndex = udp ? 1 : 0;
            Set(pipe, $"textBox_{transport}_ip", "127.0.0.1");
            Set(pipe, $"textBox_{transport}_port", port.ToString());
            if (Child<Control>(pipe, $"textBox_{transport}_ip").Text != "127.0.0.1" ||
                Child<ComboBox>(pipe, "comboBox_pipe_select").SelectedIndex != (udp ? 1 : 0) ||
                pipe.GetType().GetProperty("SettingPipe").GetValue(pipe).ToString() != (udp ? "UdpPipe" : "TcpPipe"))
                throw new InvalidOperationException("Loopback host was not retained");
        }
        if (target == "FormModbus")
        {
            Set(form, "textBox15", "1");
            Child<ComboBox>(form, "comboBox1").SelectedIndex = format;
        }
        if (target != "FormSiemensMPI") Press(form, "button1");
        if (target == "FormDAM3601")
        {
            var station = Child<TextBox>(form, "textBox_station").Text;
            var formatIndex = Child<ComboBox>(form, "comboBox_dataformat").SelectedIndex;
            var zero = Child<CheckBox>(form, "checkBox_startwith0").Checked;
            var reverse = Child<CheckBox>(form, "checkBox_stringreverse").Checked;
            Console.WriteLine($"PRESET {station}\t{formatIndex}\t{zero}\t{reverse}");
            if (!Child<Control>(form, "panel2").Enabled) throw new InvalidOperationException("DAM3601 connect failed");
            var boxes = (System.Collections.Generic.List<TextBox>)form.GetType().GetField("allTextBox",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
            int before = dialogCount;
            Press(form, "button_read_bool");
            int filled = boxes.Count(field => field.Text.Length > 0);
            void Value(string text) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
            Value(boxes.Count.ToString());
            Value(filled.ToString());
            Value((dialogCount - before).ToString());
            foreach (var field in boxes.Where(field => field.Text.Length > 0)) Value(field.Text);
            Press(form, "button2");
            return;
        }
        if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
            throw new InvalidOperationException("No STA message loop");
        var operations = Child<Control>(form, "userControlReadWriteOp1");
        var wait = Stopwatch.StartNew();
        while (!operations.Enabled && wait.ElapsedMilliseconds < 2000) { Application.DoEvents(); Thread.Sleep(2); }
        if (!operations.Enabled) throw new InvalidOperationException("Connect failed");
        if (target == "FormFanucRobot")
        {
            var readTab = Child<TabPage>(form, "tabPage2");
            ((TabControl)readTab.Parent).SelectedTab = readTab;
            Application.DoEvents();
        }
        if (target != "FormModbus")
        {
            string read = Child<ComboBox>(operations, "comboBox_read_address").Text;
            string write = Child<ComboBox>(operations, "comboBox_write_address").Text;
            string batch = target is "FormDTSU6606" or "FormFanucRobot" or "FormMelsecCipNet" ? "-" : Child<Control>(Child<Control>(form, "batchReadControl1"), "textBox_address").Text;
            Console.WriteLine($"PRESET {read}\t{write}\t{batch}");
        }
        if (electrical)
        {
            Press(form, "button3");
            // Voltage, current, power groups, factors and frequency. IDs follow the 13.0.4 form.
            foreach (int id in new[] { 1, 3, 4, 5, 6, 7, 9, 10, 11, 13, 14, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 8 })
            {
                var field = Child<TextBox>(form, "textBox" + id);
                if (!float.TryParse(field.Text, out _)) throw new InvalidOperationException("DTSU field " + id + " is empty");
                Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(field.Text)));
            }
            Press(form, "button2");
            return;
        }
        if (preferences)
        {
            ReadPreferences(form, operations);
            Press(form, "button2");
            return;
        }
        if (timed)
        {
            TimedWrites(operations);
            Press(form, "button2");
            return;
        }
        foreach (var step in display ? DeviceUiStep.ForRadix() : target == "FormModbus" ? DeviceUiStep.ForFormat(format) : DeviceUiStep.ForPlc(target))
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
                if (display)
                    Child<RadioButton>(operations, "radioButton_read_" + new[] { "int", "hex", "bit" }[step.Radix]).Checked = true;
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

    private static void ReadPreferences(Form form, Control operations)
    {
        var assembly = form.GetType().Assembly;
        var settings = assembly.GetType("HslCommunicationDemo.Program", true).GetProperty("Settings").GetValue(null);
        var fields = new[] { "TopMost", "ConfirmCloseWindow", "PenelSizeFixed", "ShowTimeOfMilliseconds", "WriteSuccessNotShowWindow", "TimerReadWriteFailedContinue", "BoolResultRender01" };
        Console.WriteLine("PRESET " + string.Join("\t", fields.Select(k => settings.GetType().GetProperty(k).GetValue(settings).ToString())));
        var main = assembly.GetType("HslCommunicationDemo.FormMain", true);
        var render = assembly.GetType("HslCommunicationDemo.DemoUtils", true).GetMethod("GetRenderTimeText");
        void Value(string text) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
        foreach (var enabled in new[] { false, true })
        {
            main.GetProperty("ShowMs").SetValue(null, enabled);
            string pattern = enabled ? "[HH:mm:ss.fff] " : "[HH:mm:ss] ";
            var clock = (string)render.Invoke(null, null);
            if (!DateTime.TryParseExact(clock, pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new InvalidOperationException("Timestamp mismatch " + clock);
            Value(pattern);
            settings.GetType().GetProperty("BoolResultRender01").SetValue(settings, enabled);
            foreach (int length in new[] { 1, 5, 9 })
            {
                var output = Child<TextBox>(operations, "textBox4");
                output.Clear();
                Set(operations, "textBox5", length.ToString());
                Set(operations, "comboBox_read_address", "10");
                Press(operations, "button_read_bool");
                var until = Stopwatch.StartNew();
                while (output.Text.Length == 0 && until.ElapsedMilliseconds < 3000)
                {
                    Application.DoEvents();
                    Thread.Sleep(2);
                }
                const string prefix = "[10] ";
                var index = output.Text.IndexOf(prefix, StringComparison.Ordinal);
                if (index < 0) throw new InvalidOperationException("Bool output " + output.Text);
                Value(output.Text.Substring(index + prefix.Length).Trim());
            }
        }
    }

    private static void TimedWrites(Control operations)
    {
        var tick = operations.GetType().GetMethod("Timer_write_Tick", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException("Timer_write_Tick");
        var active = Child<CheckBox>(operations, "checkBox_write_timer");
        var result = Child<Control>(operations, "label16");
        var readDelay = Child<TextBox>(operations, "textBox_read_timer_interval").Text;
        var writeDelay = Child<TextBox>(operations, "textBox_timer_write_interval").Text;
        Console.WriteLine("PRESET " + readDelay + "\t" + writeDelay);
        Set(operations, "comboBox_write_address", "100");
        // Drive precisely one real handler per tick. A long interval prevents a second tick
        // while the test host is handling a slow response or scheduler pause.
        Set(operations, "textBox_timer_write_interval", "60000");
        foreach (var group in DeviceUiStep.TimerCases())
        {
            Set(operations, "textBox_write_text", group.Input);
            active.Checked = true;
            try
            {
                for (int i = 0; i < group.Writes; i++)
                {
                    var previous = result.Text;
                    if (i == 0) Press(operations, "button_write_short");
                    else tick.Invoke(operations, new object[] { operations, EventArgs.Empty });
                    var until = Stopwatch.StartNew();
                    while (previous == result.Text && until.Elapsed < TimeSpan.FromSeconds(4))
                    {
                        Application.DoEvents();
                        Thread.Sleep(3);
                    }
                    if (previous == result.Text || !result.Text.EndsWith(": 0"))
                        throw new InvalidOperationException($"Timer {i} {group.Input}: {result.Text}");
                    Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(result.Text)));
                }
            }
            finally { active.Checked = false; }
        }
    }
}
