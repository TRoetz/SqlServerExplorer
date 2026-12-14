using Microsoft.Data.Sqlite;
namespace SqlDocumenter;
/// <summary>
/// Projects the relational store + EA + concerns + physical infrastructure into
/// the unified knowledge graph (graph_node + graph_edge). Impact analysis is then
/// a graph traversal (recursive CTE over graph_edge).
/// </summary>
public sealed class GraphBuilder
{
    private readonly SqliteConnection _con;
    public GraphBuilder(SqliteConnection con) => _con = con;
    public void Build()
    {
        Exec("DELETE FROM graph_edge; DELETE FROM graph_node;");
        BuildDatabaseAndObjectNodes();
        BuildForeignKeyEdges();
        BuildConsumerNodesAndUsageEdges();
        BuildConnectionEdges();
        BuildAgentToPackageEdges();
        BuildEaNodesAndEdges();
        BuildConcernNodesAndEdges();
        BuildInfrastructureNodesAndEdges();   // PATCH v2
    }
    private long Node(string type, string key, string label, string? server = null, string? database = null)
    {
        Exec("INSERT OR IGNORE INTO graph_node(node_type,node_key,label,server_name,database_name) VALUES($t,$k,$l,$s,$d);",
            ("$t", type), ("$k", key), ("$l", label), ("$s", (object?)server ?? DBNull.Value), ("$d", (object?)database ?? DBNull.Value));
        return Scalar("SELECT node_id FROM graph_node WHERE node_key=$k;", ("$k", key));
    }
    private void Edge(long src, long tgt, string rel, double confidence = 1.0, string by = "scan")
    {
        if (src == tgt) return;
        Exec("INSERT OR IGNORE INTO graph_edge(source_node_id,target_node_id,relationship_type,confidence,discovered_by) VALUES($s,$t,$r,$c,$b);",
            ("$s", src), ("$t", tgt), ("$r", rel), ("$c", confidence), ("$b", by));
    }
    private void BuildDatabaseAndObjectNodes()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT s.name AS server, d.name AS db, o.object_id, o.schema_name, o.object_name, o.object_type
            FROM db_object o JOIN database d ON d.database_id=o.database_id JOIN server s ON s.server_id=d.server_id;";
        var dbNodes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var server = r.GetString(0); var db = r.GetString(1);
            var schema = r.GetString(3); var name = r.GetString(4); var type = r.GetString(5);
            var dbKey = $"db:{server}.{db}";
            if (!dbNodes.TryGetValue(dbKey, out var dbNode)) dbNodes[dbKey] = dbNode = Node("Database", dbKey, db, server, db);
            Edge(dbNode, Node(type, $"obj:{server}.{db}.{schema}.{name}", $"{schema}.{name}", server, db), "CONTAINS");
        }
        using var dcmd = _con.CreateCommand();
        dcmd.CommandText = "SELECT s.name, d.name FROM database d JOIN server s ON s.server_id=d.server_id;";
        using var dr = dcmd.ExecuteReader();
        while (dr.Read()) Node("Database", $"db:{dr.GetString(0)}.{dr.GetString(1)}", dr.GetString(1), dr.GetString(0), dr.GetString(1));
    }
    private void BuildForeignKeyEdges()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT s.name, d.name, o.schema_name, o.object_name, fk.referenced_table
            FROM db_foreign_key fk JOIN db_object o ON o.object_id=fk.object_id
            JOIN database d ON d.database_id=o.database_id JOIN server s ON s.server_id=d.server_id;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var server = r.GetString(0); var db = r.GetString(1);
            var s = TryNode($"obj:{server}.{db}.{r.GetString(2)}.{r.GetString(3)}");
            var t = TryNode($"obj:{server}.{db}.{r.GetString(4)}");
            if (s > 0 && t > 0) Edge(s, t, "REFERENCES");
        }
    }
    private void BuildConsumerNodesAndUsageEdges()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT c.consumer_type, c.name AS consumer, c.parent_name,
                   orf.server_name, orf.database_name, orf.schema_name, orf.object_name, orf.access_type
            FROM object_ref orf JOIN query_context qc ON qc.context_id=orf.context_id JOIN consumer c ON c.consumer_id=qc.consumer_id
            WHERE orf.database_name IS NOT NULL AND orf.database_name<>'';";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var ctype = r.GetString(0); var cname = r.GetString(1);
            var parent = r.IsDBNull(2) ? null : r.GetString(2);
            var server = r.IsDBNull(3) ? null : r.GetString(3);
            var db = r.GetString(4);
            var schema = r.IsDBNull(5) ? null : r.GetString(5);
            var obj = r.GetString(6);
            var access = r.IsDBNull(7) ? "Read" : r.GetString(7);
            var consumerNode = ConsumerNode(ctype, cname, server, db, parent);
            var objKey = schema is not null ? $"obj:{server}.{db}.{schema}.{obj}" : null;
            long objNode = objKey is not null ? TryNode(objKey) : 0;
            if (objNode == 0)
                objNode = Scalar(@"SELECT gn.node_id FROM graph_node gn
                    WHERE gn.node_type IN ('Table','View','Procedure','Function')
                      AND gn.database_name=$d AND (gn.label=$o OR gn.label LIKE '%.'||$o) LIMIT 1;",
                    ("$d", db), ("$o", obj));
            if (objNode == 0) objNode = Node("Table", $"obj:{server}.{db}.{obj}", obj, server, db);
            var rel = access.Equals("Write", StringComparison.OrdinalIgnoreCase) ? "WRITES"
                    : access.Equals("Exec", StringComparison.OrdinalIgnoreCase) ? "EXECUTES" : "USES";
            Edge(consumerNode, objNode, rel);
        }
    }
    private long ConsumerNode(string ctype, string cname, string? server, string? db, string? parent)
    {
        return ctype switch
        {
            "Report"      => Node("Report", $"report:{db}:{cname}", cname, server, db),
            "SsisPackage" => Node("SsisPackage", $"pkg:{server}:{cname}", cname, server, db),
            "AgentJobStep"=> Node("AgentJob", $"job:{server}:{parent ?? cname}", parent ?? cname, server, db),
            "Procedure" or "Function" => Node(ctype, cname, LabelFromObjKey(cname), server, db),
            _             => Node(ctype, $"{ctype}:{server}:{cname}", cname, server, db)
        };
    }
    private static string LabelFromObjKey(string key)
    {
        var parts = key.StartsWith("obj:", StringComparison.Ordinal) ? key[4..].Split('.') : key.Split('.');
        return parts.Length >= 2 ? $"{parts[^2]}.{parts[^1]}" : key;
    }
    private void BuildConnectionEdges()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT c.consumer_type, c.name AS consumer, c.parent_name, cn.server, cn.database_name
            FROM connection cn JOIN consumer c ON c.consumer_id=cn.consumer_id
            WHERE cn.database_name IS NOT NULL AND cn.database_name<>'';";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var ctype = r.GetString(0); var cname = r.GetString(1);
            var parent = r.IsDBNull(2) ? null : r.GetString(2);
            var server = r.IsDBNull(3) ? null : r.GetString(3);
            var db = r.GetString(4);
            var consumerNode = ConsumerNode(ctype, cname, server, db, parent);
            var dbNode = Scalar("SELECT node_id FROM graph_node WHERE node_type='Database' AND database_name=$d LIMIT 1;", ("$d", db));
            if (dbNode == 0) dbNode = Node("Database", $"db:{server}.{db}", db, server, db);
            Edge(consumerNode, dbNode, "CONNECTS", 0.9);
        }
    }
    private void BuildAgentToPackageEdges()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT s.name AS server, j.name AS job, st.package_reference, p.qualified_name
            FROM agent_step st JOIN agent_job j ON j.agent_job_id=st.agent_job_id JOIN server s ON s.server_id=j.server_id
            LEFT JOIN ssis_package p ON p.server_id=j.server_id AND st.package_reference LIKE '%'||p.name||'%'
            WHERE st.subsystem='SSIS' AND st.package_reference IS NOT NULL;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var server = r.GetString(0); var job = r.GetString(1);
            var pref = r.IsDBNull(2) ? null : r.GetString(2);
            var qn = r.IsDBNull(3) ? null : r.GetString(3);
            var jobNode = Node("AgentJob", $"job:{server}:{job}", job, server);
            var pkgKey = qn is not null ? $"pkg:{server}:{qn}" : $"pkg:{server}:{pref}";
            var pkgNode = TryNode(pkgKey);
            if (pkgNode == 0) pkgNode = Node("SsisPackage", pkgKey, qn ?? pref ?? "(package)", server);
            Edge(jobNode, pkgNode, "EXECUTES");
        }
    }
    private void BuildEaNodesAndEdges()
    {
        using (var cmd = _con.CreateCommand())
        {
            cmd.CommandText = @"SELECT c.name AS capability, a.name AS application
                FROM capability_application ca JOIN capability c ON c.capability_id=ca.capability_id
                JOIN application a ON a.application_id=ca.application_id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                Edge(Node("Capability", $"cap:{r.GetString(0)}", r.GetString(0)),
                     Node("Application", $"app:{r.GetString(1)}", r.GetString(1)), "REALIZES", 1.0, "manual");
        }
        foreach (var (sql, type, prefix) in new[]
        {
            ("SELECT name FROM capability", "Capability", "cap:"),
            ("SELECT name FROM application", "Application", "app:")
        })
        {
            using var cmd = _con.CreateCommand(); cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read()) Node(type, prefix + r.GetString(0), r.GetString(0));
        }
        using (var cmd = _con.CreateCommand())
        {
            cmd.CommandText = @"SELECT a.name AS application, ad.database_name,
                (SELECT s.name FROM database d JOIN server s ON s.server_id=d.server_id WHERE d.name=ad.database_name LIMIT 1) AS server
                FROM application_database ad JOIN application a ON a.application_id=ad.application_id WHERE ad.database_name IS NOT NULL;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var app = r.GetString(0); var db = r.GetString(1);
                var server = r.IsDBNull(2) ? null : r.GetString(2);
                var appNode = Node("Application", $"app:{app}", app);
                var dbNode = Scalar("SELECT node_id FROM graph_node WHERE node_type='Database' AND database_name=$d LIMIT 1;", ("$d", db));
                if (dbNode == 0) dbNode = Node("Database", $"db:{server}.{db}", db, server, db);
                Edge(appNode, dbNode, "DEPLOYS", 1.0, "manual");
            }
        }
    }
    private void BuildConcernNodesAndEdges()
    {
        using var cmd = _con.CreateCommand();
        cmd.CommandText = @"SELECT c.category, c.name, ca.target_type, ca.target_name, ca.database_name
            FROM concern_assignment ca JOIN concern c ON c.concern_id=ca.concern_id;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var category = r.GetString(0); var cname = r.GetString(1);
            var ttype = r.GetString(2); var tname = r.GetString(3);
            var tdb = r.IsDBNull(4) ? "" : r.GetString(4);
            var concernNode = Node("Concern", $"concern:{category}:{cname}", cname);
            long target = ttype switch
            {
                "Capability"  => TryNode($"cap:{tname}"),
                "Application" => TryNode($"app:{tname}"),
                "Database"    => Scalar("SELECT node_id FROM graph_node WHERE node_type='Database' AND database_name=$d LIMIT 1;", ("$d", tname)),
                _             => ResolveObjectNode(tname, tdb)
            };
            if (target > 0) Edge(concernNode, target, "APPLIES_TO", 1.0, "manual");
        }
    }
    private long ResolveObjectNode(string schemaDotName, string database)
    {
        if (!string.IsNullOrWhiteSpace(database))
            return Scalar(@"SELECT node_id FROM graph_node
                WHERE node_type IN ('Table','View','Procedure','Function') AND database_name=$d AND label=$l LIMIT 1;",
                ("$d", database), ("$l", schemaDotName));
        return Scalar(@"SELECT node_id FROM graph_node
            WHERE node_type IN ('Table','View','Procedure','Function') AND label=$l LIMIT 1;", ("$l", schemaDotName));
    }
    // PATCH v2: Location -> Rack -> Host -> Database (HOSTS) so 'lose a site' traversals work.
    private void BuildInfrastructureNodesAndEdges()
    {
        using (var cmd = _con.CreateCommand())
        {
            cmd.CommandText = "SELECT location_name, name FROM rack;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var loc = r.GetString(0); var rk = r.GetString(1);
                Edge(Node("Location", $"loc:{loc}", loc), Node("Rack", $"rack:{loc}:{rk}", rk), "CONTAINS", 1.0, "manual");
            }
        }
        using (var cmd = _con.CreateCommand())
        {
            cmd.CommandText = "SELECT name, location_name, rack_name, ip_address FROM host;";
            using var r = cmd.ExecuteReader();
            var hosts = new List<(string h, string? loc, string? rk, string? ip)>();
            while (r.Read())
                hosts.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
            foreach (var (h, loc, rk, ip) in hosts)
            {
                var hostNode = Node("Host", $"host:{h}", ip is null ? h : $"{h} [{ip}]");
                if (loc is not null && rk is not null)
                    Edge(Node("Rack", $"rack:{loc}:{rk}", rk), hostNode, "CONTAINS", 1.0, "manual");
                using var q = _con.CreateCommand();
                q.CommandText = @"SELECT gn.node_id FROM graph_node gn
                    WHERE gn.node_type='Database' AND gn.server_name IN (SELECT server_name FROM server_host WHERE host_name=$h);";
                q.Parameters.AddWithValue("$h", h);
                using var dr = q.ExecuteReader();
                while (dr.Read()) Edge(hostNode, dr.GetInt64(0), "HOSTS", 1.0, "scan");
            }
        }
    }
    private long TryNode(string key) => Scalar("SELECT node_id FROM graph_node WHERE node_key=$k;", ("$k", key));
    private void Exec(string sql, params (string, object)[] ps)
    {
        using var cmd = _con.CreateCommand(); cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }
    private long Scalar(string sql, params (string, object)[] ps)
    {
        using var cmd = _con.CreateCommand(); cmd.CommandText = sql;
        foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v);
        var r = cmd.ExecuteScalar();
        return r is null or DBNull ? 0 : Convert.ToInt64(r);
    }
}
