using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

internal static class PublishedPointTable
{
    // Read the installed control's public model and its header text in memory.
    // The WinForms clipboard buttons are not invoked: they use the system clipboard.
    private static XElement ReadXml()
    {
        var input = Console.ReadLine() ?? "";
        if (input.Length > 65536) throw new InvalidDataException();
        using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(Convert.FromBase64String(input))),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
        var xml = XElement.Load(reader);
        if (xml.Name != "DataTable" || xml.Elements().Any(item => item.Name != "DataTableItem") ||
            xml.Elements().Count() > 50) throw new InvalidDataException();
        return xml;
    }

    internal static int Write(Assembly assembly, int port)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (port is < 1 or > 65535) throw new InvalidDataException();
        var type = assembly.GetType("HslCommunicationDemo.DemoControl.DataTableControl", true);
        using var table = (UserControl)Activator.CreateInstance(type);
        var xml = ReadXml();
        var load = type.GetMethod("LoadDataTable", new[] { typeof(XElement), typeof(bool) });
        load.Invoke(table, new object[] { xml, false });
        using var device = new HslCommunication.ModBus.ModbusTcpNet("127.0.0.1", port, 1);
        device.ConnectTimeOut = 2000;
        device.ReceiveTimeOut = 2000;
        var result = device.ConnectServer();
        if (!result.IsSuccess) throw new InvalidOperationException(result.Message);
        try
        {
            type.GetMethod("SetReadWriteNet").Invoke(table, new object[] { device });
            var grid = (DataGridView)type.GetField("dataGridView1", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(table);
            var get = type.GetMethod("GetDataTableItem", BindingFlags.Instance | BindingFlags.NonPublic);
            var write = type.GetMethod("WriteDataTableItem", BindingFlags.Instance | BindingFlags.NonPublic);
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                var item = get.Invoke(table, new object[] { row });
                string Field(string key) => item.GetType().GetProperty(key).GetValue(item)?.ToString() ?? "";
                if (Field("Address") == "" || Field("DefaultValue") == "") continue;
                var op = (HslCommunication.OperateResult)write.Invoke(table, new object[] { item, Field("DefaultValue") });
                Console.WriteLine($"WRITE {row.Index + 1} {(op.IsSuccess ? "OK" : "ERR")}");
                if (!op.IsSuccess)
                {
                    Console.WriteLine($"STOP {Field("Address")} {Field("DataTypeCode")} {Field("Length")} {op.Message}");
                    break;
                }
            }
        }
        finally { device.ConnectClose(); }
        return 0;
    }

    internal static int Verify(Assembly assembly)
    {
        var type = assembly.GetType("HslCommunicationDemo.DemoControl.DataTableControl", true);
        using var table = (UserControl)Activator.CreateInstance(type);
        var xml = ReadXml();
        var load = type.GetMethod("LoadDataTable", new[] { typeof(XElement), typeof(bool) });
        var save = type.GetMethod("GetDataTable", new[] { typeof(XElement), typeof(bool) });
        int n = (int)load.Invoke(table, new object[] { xml, false });
        if (n != xml.Elements().Count()) throw new InvalidOperationException("Incomplete table");
        var sentinel = new XElement("DataTable", new XElement("DataTableItem", new XAttribute("Name", "尾项"),
            new XAttribute("Address", "400"), new XAttribute("DataTypeCode", "short")));
        load.Invoke(table, new object[] { sentinel, false });
        var result = new XElement("DataTable");
        save.Invoke(table, new object[] { result, false });
        var grid = (DataGridView)type.GetField("dataGridView1", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(table);
        var fields = new[] { "Name", "Address", "DataTypeCode", "StringEncoding", "Length", "Unit", "Expression", "Description" };
        var sb = new StringBuilder();
        sb.Append(string.Join("\t", new[] { "name", "address", "type", "encoding", "length", "unit", "expression", "decs" }
            .Select(name => grid.Columns["Column_" + name].HeaderText))).Append("\r\n");
        var get = type.GetMethod("GetDataTableItem", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.IsNewRow || row.Cells[2].Value == null) continue;
            var item = get.Invoke(table, new object[] { row });
            sb.Append(string.Join("\t", fields.Select(key => item.GetType().GetProperty(key).GetValue(item)?.ToString() ?? ""))).Append("\r\n");
        }
        Console.WriteLine("POINTS " + Convert.ToBase64String(Encoding.UTF8.GetBytes(result.ToString(SaveOptions.DisableFormatting))));
        Console.WriteLine("TABLE " + Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString())));
        return 0;
    }
}
