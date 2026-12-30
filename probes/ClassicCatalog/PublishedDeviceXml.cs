using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;

internal static class PublishedDeviceXml
{
    // The original initializes some combo box data sources and embedded
    // tables in the private form initializer. Run just those initializers
    // without creating a native window, showing a dialog or connecting.
    private static readonly HashSet<string> InitializeControls = new()
    {
            "FormS7Server", "FormInovanceSerial", "FormInovanceSerialOverTcp",
            "FormInovanceTcpNet", "FormInovanceLinks", "FormOmron",
            "FormOmronUdp", "FormOmronCipServer", "FormOmronHostLink",
            "FormOmronHostLinkOverTcp", "FormOmronHostLinkCMode", "FormOmronHostLinkCModeOverTcp",
            "FormCipServer", "FormYASKAWAMemobusTcpNet", "FormYASKAWAMemobusUdpNet",
            "FormXinJEInternalServer", "FormDeltaDvpSerial", "FormDeltaSerialOverTcp",
            "FormDeltaDvpSerialAscii", "FormDeltaSerialAsciiOverTcp", "FormDeltaDvpTcpNet"
    };

    // The desktop probe feeds test-only rows through stdin. Do not open files,
    // invoke a connection or return machine settings.
    internal static int Verify(List<Type> constructors)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string line;
        int count = 0;
        while ((line = Console.ReadLine()) != null)
        {
            if (line.Length > 65536 || ++count > 200) throw new InvalidDataException("Invalid fixture stream");
            using var input = new MemoryStream(Convert.FromBase64String(line));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var element = XElement.Load(reader);
            var name = (string)element.Attribute("Type");
            if (element.Name != "Device" || (string)element.Attribute("Name") != "XBR:Fixture" ||
                (string)element.Attribute("IP") is string host && host != "127.0.0.1" ||
                element.Elements().Any(item => item.Name != "DataTableItem" && item.Name != "XbrParse" && !ValidSecsGroup(name, item) && !ValidWebGroup(name, item) &&
                        !(item.Name == "OpenParseRules" && name == "FormOpenProtocol" && item.Elements().All(i => i.Name == "OpenParseRuleItem" && !i.HasElements))) ||
                element.Attributes().Any(a => !Allowed(a.Name.LocalName) &&
                    !((name == "FormHttpClient" || name == "FormSiemensWebApi") && (a.Name == "UserName" || a.Name == "Password") && a.Value.Length == 0)))
                throw new InvalidDataException("Expected a synthetic local test case.");
            var type = constructors.Single(t => t.Name == name);
            try
            {
                using var form = (Form)Activator.CreateInstance(type);
                if (InitializeControls.Contains(name))
                {
                    form.BindingContext = new BindingContext();
                    type.GetMethod("FormSiemens_Load", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(form, new object[] { form, EventArgs.Empty });
                }
                // These three forms access an already constructed server when
                // loading or saving. Supply an empty, unstarted HSL device.
                using var server = ProvideDataModel(form);
                type.GetMethod("LoadXmlParameter", new[] { typeof(XElement) }).Invoke(form, new object[] { element });
                var result = new XElement("Device", new XAttribute("Type", type.Name),
                    new XAttribute("Guid", element.Attribute("Guid").Value), new XAttribute("Name", form.Text));
                type.GetMethod("SaveXmlParameter", new[] { typeof(XElement) }).Invoke(form, new object[] { result });
                // Only echo fields present in the synthetic input. Ignore
                // additional properties a native form may have supplied.
                result.Attributes().Where(a => element.Attribute(a.Name) == null || !Allowed(a.Name.LocalName)).Remove();
                result.Elements().Where(a => a.Name != "DataTableItem" && !ValidSecsGroup(name, a) && !ValidWebGroup(name, a) && !(name == "FormOpenProtocol" && a.Name == "OpenParseRules")).Remove();
                var bytes = Encoding.UTF8.GetBytes(result.ToString(SaveOptions.DisableFormatting));
                Console.WriteLine("XML " + Convert.ToBase64String(bytes));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FAILED " + name + " " + ex.GetBaseException().GetType().Name + " " + ex.GetBaseException().Message + " " + ex.GetBaseException().StackTrace.Split('\n')[0]);
            }
        }
        return 0;
    }

    private static IDisposable ProvideDataModel(Form form)
    {
        var key = form.GetType().Name;
        var fieldName = key switch
        {
            "FormOmronCipServer" or "FormCipServer" => "cipServer",
            "FormXinJEInternalServer" => "xinjeServer",
            _ => null
        };
        if (fieldName == null) return null;
        var field = form.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field.GetValue(form) != null) return null;
        var device = Activator.CreateInstance(field.FieldType);
        field.SetValue(form, device);
        return device as IDisposable;
    }

    private static bool ValidWebGroup(string name, XElement group) =>
        name == "FormHttpServer" && group.Name == "UserWebApis" && !group.HasElements ||
        name == "FormHttpClient" && (
            group.Name == "BodyTables" && group.Elements().All(c => c.Name == "FormTableItem" && !c.HasElements) ||
            group.Name == "Headers" && group.Elements().All(c => c.Name == "Header" && !c.HasElements) ||
            group.Name == "UserSaveApi" && group.Elements().All(c => c.Name == "HttpExtraParameter" &&
                c.Elements().All(f => (f.Name == "FormTableItem" || f.Name == "Header") && !f.HasElements)));

    private static bool ValidSecsGroup(string name, XElement group) =>
        name is ("FormSecsGem" or "FormSecsHsmsServer") &&
        group.Name.NamespaceName == "" && group.Name.LocalName.StartsWith("S", StringComparison.Ordinal) &&
        byte.TryParse(group.Name.LocalName.Substring(1), out var stream) && stream is > 0 and <= 127 &&
        group.Elements().All(item => item.Name == "SecsTreeItem");

    private static bool Allowed(string name) =>
        name.IndexOf("Password", StringComparison.OrdinalIgnoreCase) < 0 && !name.Contains("Pwd") &&
        !name.Contains("Encrypt") && !name.Contains("Plugin") && !name.Contains("File") &&
        !name.Contains("Path") && !name.Contains("Token") && !name.Contains("UserName");
}
