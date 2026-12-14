using System.Text;
using Microsoft.Data.Sqlite;
namespace SqlDocumenter;
public enum GraphFormat { Mermaid, Dot, Graphml }
public sealed class GraphExporter : IDisposable
{
    private const string Q = "\"";
    private readonly SqliteConnection _con;
    public GraphExporter(string dbPath)
    {
        if (!File.Exists(dbPath)) throw new FileNotFoundException("Lineage store not found: " + dbPath);
        _con = new SqliteConnection("Data Source=" + dbPath + ";Mode=ReadOnly"); _con.Open();
    }
    private sealed record Node(string Server, string Database, int RefCount, int ObjectCount, int ConsumerCount)
    { public string Key => Server + "\u0001" + Database; }
    private sealed record Edge(string SrvA, string DbA, string SrvB, string DbB, int Weight, bool CrossServer)
    { public string KeyA => SrvA + "\u0001" + DbA; public string KeyB => SrvB + "\u0001" + DbB; }
    private List<Node> Nodes()
    {
        var l = new List<Node>(); using var cmd = _con.CreateCommand();
        cmd.CommandText = "SELECT server_name,database_name,ref_count,object_count,consumer_count FROM v_graph_db_node ORDER BY server_name,database_name;";
        using var r = cmd.ExecuteReader(); while (r.Read()) l.Add(new Node(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)));
        return l;
    }
    private List<Edge> Edges()
    {
        var l = new List<Edge>(); using var cmd = _con.CreateCommand();
        cmd.CommandText = "SELECT srv_a,db_a,srv_b,db_b,weight,cross_server FROM v_graph_db_edge ORDER BY cross_server DESC,weight DESC;";
        using var r = cmd.ExecuteReader(); while (r.Read()) l.Add(new Edge(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5) == 1));
        return l;
    }
    public string Export(GraphFormat f)
    {
        var n = Nodes(); var e = Edges();
        return f switch { GraphFormat.Mermaid => Mermaid(n, e), GraphFormat.Dot => Dot(n, e), GraphFormat.Graphml => Graphml(n, e), _ => throw new ArgumentOutOfRangeException(nameof(f)) };
    }
    private string Mermaid(List<Node> nodes, List<Edge> edges)
    {
        var sb = new StringBuilder(); var id = new Dictionary<string, string>(); int nn = 0;
        string Id(string k) => id.TryGetValue(k, out var v) ? v : (id[k] = "N" + (nn++));
        static string San(string s) => s.Replace(Q, "'").Replace("[", "(").Replace("]", ")").Replace("\r", " ").Replace("\n", " ").Trim();
        sb.AppendLine("# Estate Database Interconnection Graph").AppendLine();
        sb.AppendLine("> " + nodes.Count + " nodes, " + edges.Count + " edges, " + edges.Count(x => x.CrossServer) + " cross-server.").AppendLine();
        sb.AppendLine("```mermaid").AppendLine("flowchart LR");
        foreach (var g in nodes.GroupBy(x => x.Server).OrderBy(g => g.Key))
        {
            sb.AppendLine("  subgraph S_" + Slug(g.Key) + "[" + Q + San(g.Key) + Q + "]").AppendLine("    direction TB");
            foreach (var nd in g.OrderBy(x => x.Database)) sb.AppendLine("    " + Id(nd.Key) + "[" + Q + San(nd.Database) + Q + "]");
            sb.AppendLine("  end");
        }
        foreach (var e in edges)
        {
            var a = Id(e.KeyA); var b = Id(e.KeyB);
            sb.AppendLine(e.CrossServer ? "  " + a + " ==>|" + Q + e.Weight + " x-server" + Q + "| " + b : "  " + a + " -->|" + Q + e.Weight + Q + "| " + b);
        }
        sb.AppendLine("```");
        return sb.ToString();
    }
    private string Dot(List<Node> nodes, List<Edge> edges)
    {
        var sb = new StringBuilder(); var id = new Dictionary<string, string>(); int nn = 0;
        string Id(string k) => id.TryGetValue(k, out var v) ? v : (id[k] = "n" + (nn++));
        static string QD(string s) => Q + s.Replace("\\", "\\\\").Replace(Q, "\\" + Q) + Q;
        sb.AppendLine("digraph Estate {").AppendLine("  graph [rankdir=LR];").AppendLine("  node [shape=box,style=" + Q + "rounded,filled" + Q + ",fillcolor=" + Q + "#e6f4ea" + Q + "];");
        int c = 0;
        foreach (var g in nodes.GroupBy(x => x.Server).OrderBy(g => g.Key))
        {
            sb.AppendLine("  subgraph cluster_" + (c++) + " {").AppendLine("    label=" + QD(g.Key) + ";");
            foreach (var nd in g.OrderBy(x => x.Database)) sb.AppendLine("    " + Id(nd.Key) + " [label=" + QD(nd.Database) + "];");
            sb.AppendLine("  }");
        }
        foreach (var e in edges)
        {
            var style = e.CrossServer ? ",color=" + Q + "#ea4335" + Q + ",style=dashed" : "";
            sb.AppendLine("  " + Id(e.KeyA) + " -> " + Id(e.KeyB) + " [label=" + Q + e.Weight + Q + style + ",dir=none];");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }
    private string Graphml(List<Node> nodes, List<Edge> edges)
    {
        var sb = new StringBuilder(); var id = new Dictionary<string, string>(); int nn = 0;
        string Id(string k) => id.TryGetValue(k, out var v) ? v : (id[k] = "n" + (nn++));
        static string X(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace(Q, "&quot;");
        sb.AppendLine("<?xml version=" + Q + "1.0" + Q + " encoding=" + Q + "UTF-8" + Q + "?>");
        sb.AppendLine("<graphml xmlns=" + Q + "http://graphml.graphdrawing.org/xmlns" + Q + ">");
        sb.AppendLine("  <key id=" + Q + "d_label" + Q + " for=" + Q + "node" + Q + " attr.name=" + Q + "label" + Q + " attr.type=" + Q + "string" + Q + "/>");
        sb.AppendLine("  <key id=" + Q + "e_weight" + Q + " for=" + Q + "edge" + Q + " attr.name=" + Q + "weight" + Q + " attr.type=" + Q + "int" + Q + "/>");
        sb.AppendLine("  <key id=" + Q + "e_xs" + Q + " for=" + Q + "edge" + Q + " attr.name=" + Q + "cross_server" + Q + " attr.type=" + Q + "boolean" + Q + "/>");
        sb.AppendLine("  <graph edgedefault=" + Q + "undirected" + Q + ">");
        foreach (var nd in nodes)
            sb.AppendLine("    <node id=" + Q + Id(nd.Key) + Q + "><data key=" + Q + "d_label" + Q + ">" + X(nd.Database) + "</data></node>");
        int ei = 0;
        foreach (var e in edges)
            sb.AppendLine("    <edge id=" + Q + "e" + (ei++) + Q + " source=" + Q + Id(e.KeyA) + Q + " target=" + Q + Id(e.KeyB) + Q + "><data key=" + Q + "e_weight" + Q + ">" + e.Weight + "</data><data key=" + Q + "e_xs" + Q + ">" + (e.CrossServer ? "true" : "false") + "</data></edge>");
        sb.AppendLine("  </graph>").AppendLine("</graphml>");
        return sb.ToString();
    }
    private static string Slug(string s) => new string(s.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
    public (int nodes, int edges, int crossServer) Stats() { var n = Nodes(); var e = Edges(); return (n.Count, e.Count, e.Count(x => x.CrossServer)); }
    public void Dispose() => _con.Dispose();
}
