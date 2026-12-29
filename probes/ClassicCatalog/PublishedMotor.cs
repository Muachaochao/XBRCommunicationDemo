using System;
using System.Collections;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using HslCommunication.Profinet.OrientalMotor;

internal static partial class PublishedFormRunner
{
    // Never use the original Connect button here. It starts a listener on every NIC.
    // Give its UDP receiver a pre-bound loopback socket and manually tick the real control.
    private static void DriveMotor(Form form)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        object Get(object owner, string name) => owner.GetType().GetField(name, fields).GetValue(owner);
        void Output(string value) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)));
        string Hex(byte[] data) => BitConverter.ToString(data).Replace("-", " ");
        var pipe = Child<Control>(form, "pipeSelectControl1");
        var port = pipe.GetType().GetProperty("TcpPortText").GetValue(pipe);
        var panel = Child<Control>(form, "motorControl");
        var motor = (OrientalMotorEipNet)Get(form, "orientalEip");
        var kind = typeof(OrientalMotorEipNet);
        var stop = Child<CheckBox>(panel, "checkBox1");
        var timer = (System.Windows.Forms.Timer)Get(panel, "timer");
        timer.Stop();
        Console.WriteLine($"PRESET {port}\t{Child<TextBox>(form, "textBox_runIdle").Text}\t{Child<TextBox>(form, "textBox_rpi").Text}\t{Child<TextBox>(form, "textBox_timeout").Text}\t{timer.Interval}\t{stop.Checked}");
        var addresses = (IDictionary)form.GetType().GetMethod("GetCIPAddressExamples").Invoke(null, null);
        foreach (string area in new[] { "Input", "Output" })
        {
            var table = (Array)addresses[area];
            Output(string.Join("|", table.Cast<object>().Select(o =>
            {
                var type = o.GetType();
                string Field(string property) => type.GetProperty(property).GetValue(o)?.ToString()?.Replace("\uFEFF", "") ?? "";
                return string.Join("\t", Field("AddressExample"), Field("AddressType"), Field("BitEnable"), Field("WordEnable"), Field("Mark"));
            })));
        }
        panel.GetType().GetMethod("SetMotor").Invoke(panel, new object[] { motor });
        var tick = panel.GetType().GetMethod("Timer_Tick", fields);
        void Tick() => tick.Invoke(panel, new object[] { timer, EventArgs.Empty });
        var forward = (byte[])kind.GetMethod("GetHandleData", fields).Invoke(motor, null);
        Output(Hex(forward));
        motor.OTConnectionId = 0x12345678;
        motor.ReceiveTimeOut = 3000;
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sender.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        sender.ReceiveTimeout = 3000;
        void SetField(string name, object value) => kind.GetField(name, fields).SetValue(motor, value);
        SetField("socketCore", receiver);
        SetField("IsStarted", true);
        var worker = new Thread(() => kind.GetMethod("ThreadReceiveUdpCycle", fields).Invoke(motor, null)) { IsBackground = true };
        worker.Start();
        try
        {
            for (int frame = 1; frame <= 3; frame++)
            {
                stop.Checked = frame == 2;
                if (frame == 2)
                {
                    var written = motor.Write("output[8]", (short)(-712));
                    if (!written.IsSuccess) throw new InvalidOperationException(written.Message);
                }
                var request = new byte[192];
                request[0] = 2; request[2] = 2; request[3] = 0x80; request[4] = 8;
                BitConverter.GetBytes(motor.TOConnectionId).CopyTo(request, 6);
                request[10] = (byte)frame; request[14] = 0xB1; request[16] = 174; request[18] = (byte)frame;
                for (int i = 0; i < 172; i++) request[20 + i] = (byte)(i * 3 + frame);
                sender.SendTo(request, receiver.LocalEndPoint);
                var response = new byte[512];
                var size = sender.Receive(response);
                Tick();
                Output(Hex(request));
                Output(Hex(response.Take(size).ToArray()));
                Output(Child<TextBox>(panel, "textBox_times").Text);
                Output(Child<TextBox>(panel, "textBox_length").Text);
                Output(Child<TextBox>(panel, "textBox_content").Text);
                Output(motor.ReadInt16("input[48]").Content.ToString());
                Output(motor.ReadByte("input[171]").Content.ToString());
                Output(motor.ReadInt16("output[8]").Content.ToString());
            }
            for (int i = 0; i < 7; i++) Tick();
            Output(Child<Label>(panel, "label4").Text);
            Output(motor.Read("input[171]", 2).IsSuccess.ToString());
            Output(motor.Write("input[0]", new byte[] { 5 }).IsSuccess.ToString());
            Output(motor.Write("output[171]", new byte[] { 5, 6 }).IsSuccess.ToString());
        }
        finally
        {
            SetField("IsStarted", false);
            receiver.Close();
            if (!worker.Join(4000)) throw new TimeoutException("Motor UDP reader did not stop");
            timer.Dispose();
            motor.Dispose();
        }
    }
}
