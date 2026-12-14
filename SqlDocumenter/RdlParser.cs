using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace SqlDocumenter;
public static class RdlParser
{
    public static List<SsrsDatasetQuery> Parse(byte[] content, out string? note)
    {
        note = null; var datasets = new List<SsrsDatasetQuery>();
        string xml;
        try { xml = DecodeContent(content); }
        catch (Exception ex) { note = $"RDL content could not be decoded: {ex.Message}"; return datasets; }
        if (string.IsNullOrWhiteSpace(xml) || xml.IndexOf("<Report", StringComparison.OrdinalIgnoreCase) < 0)
        { note = "Content is not a recognisable RDL report definition."; return datasets; }
        XDocument doc;
        try { doc = XDocument.Parse(xml, LoadOptions.None); }
        catch (Exception ex) { note = $"RDL XML parse failed: {ex.Message.Split('\n')[0]}"; return datasets; }
        foreach (var ds in Descendants(doc.Root, "DataSet"))
        {
            var dsq = new SsrsDatasetQuery { DatasetName = (string?)ds.Attribute("Name") ?? "(unnamed)" };
            var query = Element(ds, "Query");
            if (query is not null)
            {
                dsq.DataSourceName = ElementValue(query, "DataSourceName");
                dsq.CommandType = ElementValue(query, "CommandType") ?? "Text";
                dsq.CommandText = ElementValue(query, "CommandText");
            }
            foreach (var field in Descendants(ds, "Field"))
                dsq.Fields.Add((string?)field.Attribute("Name") ?? ElementValue(field, "DataField") ?? "(unnamed)");
            if (!string.IsNullOrWhiteSpace(dsq.CommandText))
            {
                var refs = dsq.CommandType.Equals("StoredProcedure", StringComparison.OrdinalIgnoreCase)
                    ? new List<string> { dsq.CommandText!.Trim() } : ExtractObjectsFromSql(dsq.CommandText!);
                dsq.ReferencedObjects.AddRange(refs);
            }
            datasets.Add(dsq);
        }
        if (datasets.Count == 0) note = "No datasets found in RDL.";
        return datasets;
    }
    private static string DecodeContent(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0) throw new InvalidOperationException("empty content");
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0x3C && bytes[1] == 0x00) return Encoding.Unicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
    }
    private static IEnumerable<XElement> Descendants(XElement? root, string localName)
        => root is null ? Enumerable.Empty<XElement>() : root.Descendants().Where(e => e.Name.LocalName == localName);
    private static XElement? Element(XElement parent, string localName)
        => parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);
    private static string? ElementValue(XElement parent, string localName)
    {
        var el = parent.Descendants().FirstOrDefault(e => e.Name.LocalName == localName);
        var v = el?.Value?.Trim(); return string.IsNullOrEmpty(v) ? null : v;
    }
    private static readonly Regex FromJoinRegex = new(
        @"\b(?:FROM|JOIN)\s+((?:\[[^\]]+\]|""[^""]+""|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|""[^""]+""|[A-Za-z_][A-Za-z0-9_$#@]*)){0,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ExecRegex = new(
        @"\bEXEC(?:UTE)?\s+((?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)){0,2})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CteRegex = new(
        @"(?:\bWITH\b|,)\s*(\[?[A-Za-z_][A-Za-z0-9_$#@]*\]?)\s+AS\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InsertRegex = new(
        @"\bINSERT\s+(?:INTO\s+)?((?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)){0,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex UpdateRegex = new(
        @"\bUPDATE\s+((?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)){0,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DeleteRegex = new(
        @"\bDELETE\s+(?:FROM\s+)?((?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)){0,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MergeRegex = new(
        @"\bMERGE\s+(?:INTO\s+)?((?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)(?:\s*\.\s*(?:\[[^\]]+\]|[A-Za-z_][A-Za-z0-9_$#@]*)){0,3})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
        { "SET", "WHERE", "VALUES", "OUTPUT", "INTO", "TOP", "DISTINCT", "SELECT", "AS", "ON", "WHEN", "THEN", "MATCHED" };
    public static List<string> ExtractObjectsFromSql(string sql)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(sql)) return result;
        var cleaned = StripCommentsAndStrings(sql);
        var cteNames = CteRegex.Matches(cleaned).Select(m => m.Groups[1].Value.Trim().Trim('[', ']')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Add(string raw)
        {
            var norm = NormalizeIdentifier(raw);
            if (norm.Length == 0) return;
            if (!norm.Contains('.') && cteNames.Contains(norm)) return;
            if (!result.Contains(norm, StringComparer.OrdinalIgnoreCase)) result.Add(norm);
        }
        foreach (Match m in FromJoinRegex.Matches(cleaned)) Add(m.Groups[1].Value);
        foreach (Match m in ExecRegex.Matches(cleaned)) Add(m.Groups[1].Value);
        return result;
    }
    public static List<(string Object, string Access)> ExtractObjectAccess(string sql)
    {
        var access = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(sql)) return new();
        var cleaned = StripCommentsAndStrings(sql);
        var cteNames = CteRegex.Matches(cleaned).Select(m => m.Groups[1].Value.Trim().Trim('[', ']')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Add(string raw, string acc)
        {
            var norm = NormalizeIdentifier(raw);
            if (norm.Length == 0) return;
            if (!norm.Contains('.') && cteNames.Contains(norm)) return;
            if (!norm.Contains('.') && SqlKeywords.Contains(norm)) return;
            var rank = new Func<string, int>(a => a == "Write" ? 3 : a == "Exec" ? 2 : 1);
            if (!access.TryGetValue(norm, out var cur) || rank(acc) > rank(cur)) access[norm] = acc;
        }
        foreach (Match m in FromJoinRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Read");
        foreach (Match m in ExecRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Exec");
        foreach (Match m in InsertRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Write");
        foreach (Match m in UpdateRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Write");
        foreach (Match m in DeleteRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Write");
        foreach (Match m in MergeRegex.Matches(cleaned)) Add(m.Groups[1].Value, "Write");
        return access.Select(kv => (kv.Key, kv.Value)).ToList();
    }
    private static string StripCommentsAndStrings(string sql)
    {
        sql = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        sql = Regex.Replace(sql, @"--[^\r\n]*", " ");
        sql = Regex.Replace(sql, @"'(?:[^']|'')*'", " ");
        return sql;
    }
    private static string NormalizeIdentifier(string raw)
    {
        var parts = raw.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().Trim('[', ']', '"')).Where(p => p.Length > 0);
        var joined = string.Join(".", parts);
        return joined.Equals("(", StringComparison.Ordinal) ? "" : joined;
    }
}
