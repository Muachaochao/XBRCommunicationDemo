using System.Xml.Linq;
using Xbr.Communication;

namespace Xbr.Desktop.Models;

public static partial class HslDeviceList
{
    private static bool WebGroup(string? form, string name) =>
        (form == "FormHttpClient" && name is ("Headers" or "BodyTables" or "UserSaveApi")) ||
        (form == "FormHttpServer" && name == "UserWebApis");

    private static HttpBookmark ReadHttp(XElement element, bool server)
    {
        var options = new Fields(element);
        if (server && options.Flag("LoginAccessControl"))
            throw new NotSupportedException("本机模拟 HTTP 服务不导入账号访问规则。");
        static WebField[] Rows(XElement? root, string tag) => root?.Elements(tag)
            .Select(node => new Fields(node))
            .Select(row => new WebField(row.Value("Key"), row.Text("Value"), row.Text("Desc"), row.Flag("Enabled", true)))
            .Where(row => row.Key.Length > 0 && !WebPrivacy.Sensitive(row.Key))
            .ToArray() ?? [];
        static WebRequestData Parse(XElement root, bool cache)
        {
            XElement? settings = cache ? root.Element("HttpExtraParameter") : root;
            var data = new Fields(root);
            var extra = new Fields(settings ?? new XElement("HttpExtraParameter"));
            var kind = (WebBody)extra.Number(cache ? "ContentType" : "BodyType", 2, 0, 4);
            string type = extra.Value("ContentTypeHeader", kind switch
            {
                WebBody.None => "",
                WebBody.UrlEncoded => "application/x-www-form-urlencoded",
                WebBody.Multipart => "multipart/form-data",
                WebBody.Binary => "application/octet-stream",
                _ => "application/json"
            });
            string path = cache ? extra.Value("Url", data.Value("ApiTopic", "A")) : data.Value("XbrUrl", "A");
            var request = new WebRequestData(data.Value(cache ? "HttpMethod" : "XbrHttpMethod", "GET").ToUpperInvariant(),
                path, kind, type, data.Text(cache ? "ExamplePayload" : "BodyContent"),
                Rows(cache ? settings : root.Element("Headers"), "Header"),
                Rows(cache ? settings : root.Element("BodyTables"), "FormTableItem"),
                data.Text("Description"), data.Text("MethodSignature"));
            request.Validate();
            return WebPrivacy.Clean(request);
        }
        var current = server ? WebRequestData.Default : Parse(element, false);
        var cached = element.Elements("UserSaveApi").Select(x => Parse(x, true)).ToArray();
        if (cached.Length > 100) throw new InvalidDataException("HTTP 缓存记录过多。");
        var routes = element.Elements("UserWebApis").Select(x => new Fields(x)).Select(f =>
            new WebRoute(f.Value("Name"), f.Value("HttpMethod", "GET"), f.Value("ContentType", "application/json"), f.Text("Body"))).ToArray();
        using var validator = new WebDeviceServer();
        validator.SetRoutes(routes);
        return new(options.Flag("UseHttps"), options.Flag("UseEncodingISO"), options.Flag("IsCrossDomain", true),
            options.Flag("XbrNoRecord"), current, cached, routes,
            options.Number("XbrHttpTab", server ? 2 : 0, 0, 5), options.Number("XbrHttpFormat", 0, 0, 4));
    }

    private static void WriteHttp(XElement element, ConnectionBookmark entry, HttpBookmark prefs, bool server)
    {
        static IEnumerable<XElement> Rows(WebField[] items, string tag) =>
            items.Where(x => !WebPrivacy.Sensitive(x.Key)).Select(x => new XElement(tag,
                new XAttribute("Key", x.Key), new XAttribute("Value", x.Value), new XAttribute("Desc", x.Description),
                tag == "Header" ? new XAttribute("Enabled", x.Enabled) : null));
        var set = element.SetAttributeValue;
        set("XbrHttpTab", prefs.Tab);
        set("XbrHttpFormat", prefs.Format);
        set("XbrNoRecord", prefs.NoRecord);
        set("IsCrossDomain", prefs.CrossDomain);
        if (server)
        {
            set("LoginAccessControl", false);
            foreach (var route in prefs.Routes)
                element.Add(new XElement("UserWebApis", new XAttribute("Name", route.Path), new XAttribute("HttpMethod", route.Method),
                    new XAttribute("ContentType", route.ContentType), new XAttribute("Body", route.Body)));
            return;
        }
        // The WinForms loader requires both attributes even when no credentials were configured.
        set("UserName", "");
        set("Password", "");
        set("UseHttps", prefs.Https);
        set("UseEncodingISO", prefs.Latin1);
        set("Timeout", entry.ResponseTimeout is null or 100000 ? "" : entry.ResponseTimeout.Value.ToString());
        var request = WebPrivacy.Clean(prefs.Request);
        set("XbrHttpMethod", request.Method);
        set("XbrUrl", request.Path);
        set("BodyType", (int)request.Kind);
        set("BodyContent", request.Body);
        set("ContentTypeHeader", request.ContentType);
        element.Add(new XElement("Headers", Rows(request.Headers, "Header")));
        element.Add(new XElement("BodyTables", Rows(request.Fields, "FormTableItem")));
        foreach (var original in prefs.Saved)
        {
            var saved = WebPrivacy.Clean(original);
            element.Add(new XElement("UserSaveApi", new XAttribute("ApiTopic", saved.Path),
                new XAttribute("Description", saved.Description), new XAttribute("MethodSignature", saved.Signature),
                new XAttribute("ExamplePayload", saved.Body), new XAttribute("HttpMethod", saved.Method),
                new XElement("HttpExtraParameter", new XAttribute("ContentType", (int)saved.Kind), new XAttribute("Url", saved.Path),
                    new XAttribute("ContentTypeHeader", saved.ContentType), Rows(saved.Fields, "FormTableItem"), Rows(saved.Headers, "Header"))));
        }
    }
}
