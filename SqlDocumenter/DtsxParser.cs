using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace SqlDocumenter;
public static class DtsxParser
{
    public static List<SsisConnectionInfo> ParseConnections(string packageXml, out string? note)
    {
        note = null; var connections = new List<SsisConnectionInfo>();
        if (string.IsNullOrWhiteSpace(packageXml)) { note = "Empty package definition."; return connections; }
        XDocument doc;
        try { doc = XDocument.Parse(packageXml, LoadOptions.None); }
        catch (Exception ex) { note = $"Package XML parse failed: {ex.Message.Split('\n')[0]}"; return connections; }
        foreach (var cm in doc.Descendants().Where(e => e.Name.LocalName == "ConnectionManager"))
        {
            var name = AttrByLocalName(cm, "ObjectName") ?? "(unnamed)";
            var connStr = FindConnectionString(cm);
            var info = new SsisConnectionInfo { Name = name, Raw = Sanitize(connStr) };
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                info.Server = ExtractKey(connStr!, "Data Source", "Server");
                info.Database = ExtractKey(connStr!, "Initial Catalog", "Database");
                info.Provider = ExtractKey(connStr!, "Provider");
            }
            connections.Add(info);
        }
        if (connections.Count == 0) note = "No connection managers found in package.";
        return connections;
    }

    // [v3] publisher fingerprints (case-insensitive substring match)
    private static readonly (string Publisher, bool IsTaskFactory, string[] Tokens)[] KnownPublishers =
    {
        ("Task Factory", true,  new[] { "taskfactory", "task factory", "pragmatic works", "pragmaticworks", "sentryone" }),
        ("CozyRoc",      false, new[] { "cozyroc" }),
        ("KingswaySoft", false, new[] { "kingswaysoft", "ssis integration toolkit", "ssis productivity pack" }),
        ("Theobald",     false, new[] { "theobald", "xtract is" }),
        ("ZappySys",     false, new[] { "zappysys" }),
    };

    /// <summary>
    /// [v3] Extracts data-flow components and control-flow tasks from a package definition,
    /// classifying each as native Microsoft vs a known third-party runtime (Task Factory,
    /// CozyRoc, KingswaySoft, ...). Sets usesTaskFactory when any Task Factory component/task
    /// is present. Namespace-agnostic; defensive.
    /// </summary>
    public static List<SsisComponentInfo> ParseComponents(string packageXml, out bool usesTaskFactory)
    {
        usesTaskFactory = false;
        var list = new List<SsisComponentInfo>();
        if (string.IsNullOrWhiteSpace(packageXml)) return list;
        XDocument doc;
        try { doc = XDocument.Parse(packageXml, LoadOptions.None); }
        catch { return list; }

        // Data-flow components.
        foreach (var comp in doc.Descendants().Where(e => e.Name.LocalName == "component"))
        {
            var name = AttrByLocalName(comp, "name") ?? "(unnamed)";
            var uct = comp.Descendants().FirstOrDefault(e => e.Name.LocalName == "property"
                        && string.Equals(AttrByLocalName(e, "name"), "UserComponentTypeName", StringComparison.OrdinalIgnoreCase))?.Value;
            var typeName = !string.IsNullOrWhiteSpace(uct) ? uct!.Trim() : (AttrByLocalName(comp, "componentClassID") ?? "");
            AddComponent(list, ref usesTaskFactory, name, "DataFlowComponent", typeName);
        }
        // Control-flow tasks (skip the pipeline host).
        foreach (var ex in doc.Descendants().Where(e => e.Name.LocalName == "Executable"))
        {
            var et = AttrByLocalName(ex, "ExecutableType");
            if (string.IsNullOrWhiteSpace(et) || et!.IndexOf("pipeline", StringComparison.OrdinalIgnoreCase) >= 0) continue;
            var name = AttrByLocalName(ex, "ObjectName") ?? "(task)";
            AddComponent(list, ref usesTaskFactory, name, "ControlFlowTask", et);
        }
        return list;
    }

    private static void AddComponent(List<SsisComponentInfo> list, ref bool usesTf, string name, string kind, string typeName)
    {
        var (publisher, thirdParty, isTf) = Classify(typeName);
        if (isTf) usesTf = true;
        list.Add(new SsisComponentInfo
        {
            Name = name, Kind = kind, TypeName = typeName,
            Publisher = publisher, IsThirdParty = thirdParty, IsTaskFactory = isTf
        });
    }

    private static (string? publisher, bool thirdParty, bool isTaskFactory) Classify(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName)) return (null, false, false);
        var low = typeName.ToLowerInvariant();
        foreach (var (pub, isTf, tokens) in KnownPublishers)
            if (tokens.Any(t => low.Contains(t)))
                return (pub, true, isTf);
        if (low.StartsWith("microsoft") || low.Contains("microsoft.") || low.StartsWith("ssis.") || low.StartsWith("dts."))
            return ("Microsoft (native)", false, false);
        if (typeName.Contains(',') || typeName.Contains('.')) return ("Third-party", true, false);
        return (null, false, false);
    }

    private static string? AttrByLocalName(XElement el, string localName)
        => el.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;
    private static string? FindConnectionString(XElement cm)
    {
        var attr = cm.Descendants().SelectMany(e => e.Attributes()).FirstOrDefault(a => a.Name.LocalName.Equals("ConnectionString", StringComparison.OrdinalIgnoreCase))?.Value;
        if (!string.IsNullOrWhiteSpace(attr)) return attr;
        var prop = cm.Descendants().FirstOrDefault(e => e.Name.LocalName == "Property" && string.Equals(AttrByLocalName(e, "Name"), "ConnectionString", StringComparison.OrdinalIgnoreCase));
        return prop?.Value;
    }
    private static string? ExtractKey(string cs, params string[] keys)
    {
        foreach (var key in keys)
        {
            var m = Regex.Match(cs, $@"(?:^|;)\s*{Regex.Escape(key)}\s*=\s*([^;]+)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return null;
    }
    private static string? Sanitize(string? cs)
        => string.IsNullOrWhiteSpace(cs) ? cs : Regex.Replace(cs, @"(?:^|;)\s*(password|pwd)\s*=\s*[^;]*", ";Password=***", RegexOptions.IgnoreCase);
}
