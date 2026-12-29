using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using HslCommunicationDemo.DemoControl;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            var release = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Classic", "HslCommunicationDemo.exe");
            if (args.Length == 3 && args[0] == "--electrical")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), 0, "FormDTSU6606", electrical: true);
            if (args.Length == 3 && args[0] == "--preferences")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), int.Parse(args[2]), preferences: true);
            if (args.Length == 3 && args[0] == "--timer")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), int.Parse(args[2]), timed: true);
            if (args.Length == 3 && args[0] == "--radix")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), int.Parse(args[2]), display: true);
            if (args.Length == 3 && args[0] == "--modbus")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), int.Parse(args[2]));
            if (args.Length == 3 && args[0] == "--plc")
                return PublishedFormRunner.Run(Assembly.LoadFrom(release), int.Parse(args[1]), 0, args[2]);
            if (args.Length == 2 && args[0] == "--point-write")
                return PublishedPointTable.Write(Assembly.LoadFrom(release), int.Parse(args[1]));
            if (args.Length == 1 && args[0] == "--point-table")
                return PublishedPointTable.Verify(Assembly.LoadFrom(release));
            if (args.Length == 1 && args[0] == "--device-xml")
                return Verify(Assembly.LoadFrom(release), true, checkXml: true);
            if (args.Length > 1 && args[0] == "--defaults")
                return Verify(Assembly.LoadFrom(release), true, args.Skip(1).ToArray());
            if (Verify(typeof(FormPanelLeft).Assembly, false) != 0) return 1;
            return File.Exists(release) ? Verify(Assembly.LoadFrom(release), true) : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().GetType().Name + " " + ex.GetBaseException().Message);
            Console.Error.WriteLine(ex.GetBaseException().StackTrace);
            return 1;
        }
    }

    private static int Verify(Assembly assembly, bool published, string[] requests = null, bool checkXml = false)
    {
        // In-memory defaults for the tree sort mode. Never load the user's profile.
        var settings = assembly.GetType("HslCommunicationDemo.Program").GetProperty("Settings");
        settings.SetValue(null, Activator.CreateInstance(settings.PropertyType));
        var type = assembly.GetType(typeof(FormPanelLeft).FullName, true);
        using var panel = (Form)Activator.CreateInstance(type, new object[] { null, null, null });
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        type.GetMethod("TreeViewIni", flags).Invoke(panel, null);
        var catalog = (List<TreeNode>)type.GetField("nodeCollection", flags).GetValue(panel);
        var original = new List<string>();
        var constructors = new List<Type>();
        foreach (var group in catalog)
        {
            original.Add(group.Text);
            foreach (TreeNode item in group.Nodes)
            {
                var target = (Type)item.Tag;
                if (!typeof(Form).IsAssignableFrom(target) || target.IsAbstract || target.GetConstructor(Type.EmptyTypes) == null)
                    throw new InvalidOperationException(target.FullName);
                original.Add(target.Name + "\t" + item.Text);
                constructors.Add(target);
            }
        }
        var actual = File.ReadAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Devices.tsv"))
            .Select(line => line.Split('\t')).Select(fields => fields[0] == "group" ? fields[2] : fields[1] + "\t" + fields[2]).ToList();
        if (published && assembly.GetType("HslCommunicationDemo.FanucCncServer") != null)
            actual.Insert(actual.FindIndex(row => row.StartsWith("FormCncFanuc\t")) + 1, "FormFanucCncServer\tFanuc 0i Server [测试]");
        if (!actual.SequenceEqual(original))
        {
            var index = Enumerable.Range(0, Math.Max(original.Count, actual.Count)).First(i => original.ElementAtOrDefault(i) != actual.ElementAtOrDefault(i));
            Console.Error.WriteLine($"Directory mismatch at {index}: {original.ElementAtOrDefault(index)} vs {actual.ElementAtOrDefault(index)}");
            return 1;
        }
        Console.WriteLine($"{assembly.GetName().Name}: matched {catalog.Count} groups, {constructors.Count} pages in order.");
        if (checkXml) return PublishedDeviceXml.Verify(constructors);
        if (requests != null)
        {
            foreach (var request in requests)
            {
                var parts = request.Split(':');
                var target = constructors.Single(t => t.Name == parts[0]);
                try { PublishedFormRunner.Defaults(target, parts[1]); }
                catch (Exception error) { Console.Error.WriteLine(target.Name); Console.Error.WriteLine(error); return 1; }
            }
        }
        if (published) return 0;
        var failures = 0;
        foreach (var target in constructors)
        {
            try
            {
                // Constructors load the original .resx. Never show a window or trigger a connection.
                using var form = (Form)Activator.CreateInstance(target);
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine(target.Name + ": " + error.GetBaseException().Message);
            }
        }
        Console.WriteLine($"Classic constructors: {constructors.Count - failures}/{constructors.Count}.");
        return failures == 0 ? 0 : 1;
    }
}
