using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using HslCommunication.Enthernet.Redis;

internal static partial class PublishedFormRunner
{
    private static void DriveRedis(Form form, string target, int port)
    {
        void Output(string item) => Console.WriteLine("VALUE " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(item)));
        string Text(string id) => Child<TextBox>(form, id).Text;
        void Preset(params object[] fields) => Console.WriteLine("PRESET " + string.Join("\t", fields));
        void Wait(Func<bool> ready, string item)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(5); }
            if (!ready()) throw new TimeoutException(item);
        }
        const string host = "127.0.0.1";
        if (target == "FormRedisMain")
        {
            var type = form.GetType();
            var settingsType = type.Assembly.GetType("HslRedisDesktop.RedisSettings", true);
            var settings = Activator.CreateInstance(settingsType);
            void Assign(string field, object value) => settingsType.GetProperty(field).SetValue(settings, value);
            Assign("Name", "loopback"); Assign("IpAddress", host); Assign("Port", port); Assign("Password", "");
            var tree = Child<TreeView>(form, "treeView1");
            var root = tree.Nodes.Add("loopback"); root.Tag = settings;
            void Invoke(string method, TreeNode node) =>
                type.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, new object[] { node, true });
            try
            {
                Invoke("RefreshRedisKey", root);
                Output(root.Nodes.Count.ToString());
                Output(root.Nodes[0].Text);
                Invoke("RefreshDbKeys", root.Nodes[0]);
                void Enumerate(TreeNode node)
                {
                    if (node.Tag is string key) Output(key);
                    foreach (TreeNode child in node.Nodes) Enumerate(child);
                }
                Enumerate(root.Nodes[0]);
            }
            finally { (settingsType.GetProperty("Redis").GetValue(settings) as RedisClient)?.ConnectClose(); }
            return;
        }
        if (target == "FormRedisCopy")
        {
            Preset(Text("textBox1"), Text("textBox2"), Text("textBox8"), Text("textBox6").Length,
                Text("textBox5"), Text("textBox9"), Text("textBox7"));
            Set(form, "textBox1", host);
            Set(form, "textBox2", port.ToString());
            Set(form, "textBox6", host);
            Set(form, "textBox5", port.ToString());
            Set(form, "textBox9", "1");
            Press(form, "button2");
            Press(form, "button4");
            Wait(() => Text("textBox10").Contains("Copy Finish") || Text("textBox10").Contains("Failed"), "Copy");
            if (!Text("textBox10").Contains("Copy Finish")) throw new Exception(Text("textBox10"));
            Output("Copy Finish");
            Child<Button>(form, "button3").PerformClick();
            return;
        }
        if (target == "FormRedisSubscribe")
            Preset(Text("textBox1"), Text("textBox2"), Text("textBox3").Length, Text("textBox5"));
        else
            Preset(Text("textBox1"), Text("textBox2"), Text("textBox3").Length, Text("textBox_write_key"),
                Text("textBox_get_key"), Text("textBox4").Length, Text("textBox6"), Text("textBox9"), Text("textBox_redis_cmd"));
        Set(form, "textBox1", host);
        Set(form, "textBox2", port.ToString());
        Press(form, "button1");
        if (target == "FormRedisSubscribe")
        {
            Press(form, "button3");
            using (var publisher = new RedisClient(host, port, ""))
            {
                if (!publisher.Publish("A", "XBR-123").IsSuccess) throw new Exception("publish");
                Wait(() => Text("textBox4").Contains("Message:XBR-123"), "notification");
                Output(Text("textBox4").Contains("Topic:[A] Message:XBR-123") ? "A=XBR-123" : "mismatch");
            }
            Press(form, "button4");
            Press(form, "button2");
            return;
        }
        Set(form, "textBox4", "123");
        Press(form, "button_set_key");
        Press(form, "button_get_key");
        Output(Text("textBox_get_result"));
        Press(form, "button_redis_EXISTS");
        Press(form, "button_redis_PERSIST");
        Press(form, "button_redis_INCR");
        Press(form, "button_get_key");
        Output(Text("textBox_get_result"));
        Press(form, "button_redis_DECR");
        Press(form, "button_redis_STRLEN");
        Press(form, "button_redis_execute_cmd");
        Output(Text("textBox_get_result"));
        Press(form, "button12");
        Press(form, "button9");
        Press(form, "button10");
        Set(form, "textBox_write_key", "B");
        Press(form, "button11");
        Press(form, "button2");
    }
}
