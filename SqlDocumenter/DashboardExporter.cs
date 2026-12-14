using System.Text;
using Microsoft.Data.Sqlite;
namespace SqlDocumenter;
public sealed class DashboardExporter : IDisposable
{
    private readonly SqliteConnection _con;
    public DashboardExporter(string dbPath)
    {
        if (!File.Exists(dbPath)) throw new FileNotFoundException("Lineage store not found: " + dbPath);
        _con = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly"); _con.Open();
    }
    private string Vj(string view, string fallback)
    {
        using var cmd = _con.CreateCommand(); cmd.CommandText = $"SELECT json FROM {view};";
        var v = cmd.ExecuteScalar(); return v is null or DBNull ? fallback : (string)v;
    }
    private long Count(string sql) { using var c = _con.CreateCommand(); c.CommandText = sql; var r = c.ExecuteScalar(); return r is null or DBNull ? 0 : Convert.ToInt64(r); }
    public string BuildJson()
    {
        var summary = "{" +
            $"\"servers\":{Count("SELECT COUNT(*) FROM server")},\"databases\":{Count("SELECT COUNT(*) FROM database")}," +
            $"\"objects\":{Count("SELECT COUNT(*) FROM db_object")},\"columns\":{Count("SELECT COUNT(*) FROM db_column")}," +
            $"\"reports\":{Count("SELECT COUNT(*) FROM ssrs_report")},\"packages\":{Count("SELECT COUNT(*) FROM ssis_package")}," +
            $"\"agentJobs\":{Count("SELECT COUNT(*) FROM agent_job")},\"crossDbJoins\":{Count("SELECT COUNT(*) FROM v_cross_db_join")}," +
            $"\"crossServerEdges\":{Count("SELECT COUNT(*) FROM v_graph_db_edge WHERE cross_server=1")}}}";
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append("\"generated\":\"").Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Append("\",");
        sb.Append("\"summary\":").Append(summary).Append(',');
        sb.Append("\"graph\":").Append(Vj("v_json_graph", "{\"nodes\":[],\"links\":[]}")).Append(',');
        sb.Append("\"inventory\":").Append(Vj("v_json_inventory", "[]")).Append(',');
        sb.Append("\"crossDbJoins\":").Append(Vj("v_json_cross_db", "[]")).Append(',');
        sb.Append("\"objectUsage\":").Append(Vj("v_json_object_usage", "[]"));
        sb.Append('}');
        return sb.ToString();
    }
    public void Dispose() => _con.Dispose();
}
