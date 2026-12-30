using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using HslCommunication.Profinet.Knx;

internal static partial class PublishedFormRunner
{
    private static void DriveKnx(Form form, int port)
    {
        void Output(string item) => Console.WriteLine("VALUE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(item)));
        string Text(string field) => Child<TextBox>(form, field).Text;
        void Wait(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 3500) { Application.DoEvents(); Thread.Sleep(5); }
            if (!ready()) throw new TimeoutException("KNX loopback");
        }
        Console.WriteLine("PRESET " + string.Join("\t", Text("R_IP"), Text("R_PROT"), Text("modbus_prot"), Text("addr"), Text("data_box"), Text("data").Length));
        foreach (var group in new[] { "0/0/0", "1/1/1", "1/2/3", "15/7/255", "16/0/0", "31/7/255" })
        {
            Set(form, "data_box", group);
            Press(form, "button7");
            Output(Text("out_box"));
        }
        var stop = Child<Button>(form, "Sotp_list_button");
        var resume = Child<Button>(form, "Run_list_button");
        stop.PerformClick();
        if (!resume.Enabled || stop.Enabled) throw new Exception("Pause list failed");
        resume.PerformClick();
        if (resume.Enabled || !stop.Enabled) throw new Exception("Resume list failed");
        // The original start handler also opens TCP 504 on all interfaces.
        // Supply the form with its own connected loopback UDP pipe instead.
        var link = (KnxUdp)form.GetType().GetField("kNX_Connection", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
        link.LocalEndpoint = new IPEndPoint(IPAddress.Any, 0);
        link.RouEndpoint = new IPEndPoint(IPAddress.Loopback, port);
        link.ConnectKnx();
        Wait(() => link.IsConnect);
        var values = new ConcurrentQueue<byte>();
        link.KnxCode.GetData_msg += (group, length, value) =>
        {
            if (group == 2305 && length == 1) values.Enqueue(value[0]);
        };
        Child<Button>(form, "button2").Enabled = true;
        Child<Button>(form, "button3").Enabled = true;
        void Run(string input, int expected)
        {
            if (input != null) Set(form, "data", input);
            Press(form, input == null ? "button3" : "button2");
            Wait(() => values.Count >= expected);
        }
        Run(null, 1);
        Run("1", 2);
        Run(null, 3);
        Run("0", 4);
        foreach (var value in values) Output(value.ToString());
    }
}
