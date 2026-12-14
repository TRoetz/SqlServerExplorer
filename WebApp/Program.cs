using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

string StorePath() =>
    Environment.GetEnvironmentVariable("SQLDOC_DB") ?? args.FirstOrDefault(a => !a.StartsWith("--"))
    ?? app.Configuration["StorePath"] ?? "estate.db";

SqliteConnection Open()
{
    var path = StorePath();
    if (!File.Exists(path)) throw new FileNotFoundException($"SQLite store not found at '{path}'.");
    var con = new SqliteConnection($"Data Source={path};Mode=ReadOnly"); con.Open(); return con;
}
IResult Json(string body) => Results.Content(body, "application/json");
string JsonScalar(string sql, string fallback, params (string, object?)[] ps)
{
    using var con = Open(); using var cmd = con.CreateCommand(); cmd.CommandText = sql;
    foreach (var (k, v) in ps) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
    var v2 = cmd.ExecuteScalar(); return v2 is null or DBNull ? fallback : (string)v2;
}
string ViewJson(string view, string fallback) => JsonScalar($"SELECT json FROM {view};", fallback);

app.MapGet("/api/dashboard", () =>
{
    using var con = Open();
    long C(string sql) { using var c = con.CreateCommand(); c.CommandText = sql; var r = c.ExecuteScalar(); return r is null or DBNull ? 0 : Convert.ToInt64(r); }
    string V(string v, string f) { using var c = con.CreateCommand(); c.CommandText = $"SELECT json FROM {v};"; var r = c.ExecuteScalar(); return r is null or DBNull ? f : (string)r; }
    var summary = $"{{\"servers\":{C("SELECT COUNT(*) FROM server")},\"databases\":{C("SELECT COUNT(*) FROM database")}," +
        $"\"objects\":{C("SELECT COUNT(*) FROM db_object")},\"columns\":{C("SELECT COUNT(*) FROM db_column")}," +
        $"\"reports\":{C("SELECT COUNT(*) FROM ssrs_report")},\"packages\":{C("SELECT COUNT(*) FROM ssis_package")}," +
        $"\"agentJobs\":{C("SELECT COUNT(*) FROM agent_job")},\"applications\":{C("SELECT COUNT(*) FROM application")}," +
        $"\"capabilities\":{C("SELECT COUNT(*) FROM capability")},\"concerns\":{C("SELECT COUNT(*) FROM concern")}," +
        $"\"locations\":{C("SELECT COUNT(*) FROM location")},\"hosts\":{C("SELECT COUNT(*) FROM host")}," +
        $"\"taskFactoryPackages\":{C("SELECT COUNT(DISTINCT ssis_package_id) FROM ssis_component WHERE is_task_factory=1")}," +
        $"\"graphNodes\":{C("SELECT COUNT(*) FROM graph_node")},\"graphEdges\":{C("SELECT COUNT(*) FROM graph_edge")}}}";
    var body = "{\"generated\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\"summary\":" + summary +
        ",\"graph\":" + V("v_json_graph", "{\"nodes\":[],\"links\":[]}") + ",\"inventory\":" + V("v_json_inventory", "[]") +
        ",\"crossDbJoins\":" + V("v_json_cross_db", "[]") + ",\"objectUsage\":" + V("v_json_object_usage", "[]") + "}";
    return Json(body);
});

app.MapGet("/api/databases", () => Json(JsonScalar(@"
    SELECT json_group_array(json_object('id',d.database_id,'server',s.name,'database',d.name,'sizeMb',d.size_mb,'isSsrs',d.is_ssrs_catalog,
        'tables',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Table'),
        'views',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='View'),
        'procs',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Procedure'),
        'funcs',(SELECT COUNT(*) FROM db_object o WHERE o.database_id=d.database_id AND o.object_type='Function')))
    FROM database d JOIN server s ON s.server_id=d.server_id ORDER BY s.name,d.name;", "[]")));

app.MapGet("/api/database/{id:long}/objects", (long id) => Json(JsonScalar(@"
    SELECT json_group_array(json_object('id',object_id,'schema',schema_name,'name',object_name,'type',object_type,'rows',row_count,'sizeMb',size_mb,
        'columns',(SELECT COUNT(*) FROM db_column c WHERE c.object_id=o.object_id),'description',description))
    FROM db_object o WHERE o.database_id=$id ORDER BY object_type,schema_name,object_name;", "[]", ("$id", id))));

app.MapGet("/api/object/{id:long}", (long id) => Json(JsonScalar(@"
    SELECT json_object('id',o.object_id,'database',(SELECT name FROM database WHERE database_id=o.database_id),
        'server',(SELECT s.name FROM database d JOIN server s ON s.server_id=d.server_id WHERE d.database_id=o.database_id),
        'schema',o.schema_name,'name',o.object_name,'type',o.object_type,'rows',o.row_count,'sizeMb',o.size_mb,'description',o.description,
        'columns',(SELECT json_group_array(json_object('ordinal',ordinal,'name',name,'type',data_type,'nullable',is_nullable,'pk',is_primary_key,'identity',is_identity,'default',default_definition,'description',description)) FROM db_column WHERE object_id=o.object_id ORDER BY ordinal),
        'indexes',(SELECT json_group_array(json_object('name',name,'type',type,'unique',is_unique,'pk',is_primary_key,'keys',key_columns,'included',included_columns)) FROM db_index WHERE object_id=o.object_id),
        'foreignKeys',(SELECT json_group_array(json_object('name',name,'columns',columns,'references',referenced_table,'refColumns',referenced_columns,'onDelete',delete_action)) FROM db_foreign_key WHERE object_id=o.object_id),
        'parameters',(SELECT json_group_array(json_object('name',name,'type',data_type,'output',is_output)) FROM routine_parameter WHERE object_id=o.object_id ORDER BY ordinal))
    FROM db_object o WHERE o.object_id=$id;", "{}", ("$id", id))));

app.MapGet("/api/database/{id:long}/er", (long id) => Json(JsonScalar(@"
    SELECT json_object(
        'nodes',(SELECT json_group_array(json_object('id',schema_name||'.'||object_name,'name',object_name,'schema',schema_name,'rows',row_count,'objectId',object_id,
            'columns',(SELECT COUNT(*) FROM db_column c WHERE c.object_id=o.object_id))) FROM db_object o WHERE o.database_id=$id AND o.object_type='Table'),
        'links',(SELECT json_group_array(json_object('source',o.schema_name||'.'||o.object_name,'target',fk.referenced_table,'name',fk.name,'columns',fk.columns,'onDelete',fk.delete_action))
            FROM db_foreign_key fk JOIN db_object o ON o.object_id=fk.object_id WHERE o.database_id=$id));", "{\"nodes\":[],\"links\":[]}", ("$id", id))));

app.MapGet("/api/timeline/ssis", (int? limit) => Json(JsonScalar(@"
    SELECT json_group_array(json_object('package',package_name,'project',project_name,'status',status,'start',start_time,'duration',duration_sec,'executedAs',executed_as,'server',server_name))
    FROM (SELECT * FROM ssis_execution WHERE start_time IS NOT NULL ORDER BY start_time DESC LIMIT $lim);", "[]", ("$lim", limit ?? 500))));
app.MapGet("/api/timeline/agent", (int? limit) => Json(JsonScalar(@"
    SELECT json_group_array(json_object('job',job_name,'status',status,'run',run_time,'duration',duration_sec,'server',server_name))
    FROM (SELECT * FROM agent_run WHERE run_time IS NOT NULL ORDER BY run_time DESC LIMIT $lim);", "[]", ("$lim", limit ?? 500))));

app.MapGet("/api/applications", () => Json(ViewJson("v_json_applications", "[]")));
app.MapGet("/api/capabilities", () => Json(ViewJson("v_json_capabilities", "[]")));
app.MapGet("/api/concerns", () => Json(ViewJson("v_json_concerns", "[]")));
app.MapGet("/api/infrastructure", () => Json(ViewJson("v_json_infrastructure", "[]")));
app.MapGet("/api/knowledge-graph", () => Json(ViewJson("v_json_knowledge_graph", "{\"nodes\":[],\"links\":[]}")));
// [v3] SSIS / runtime assessment.
app.MapGet("/api/assessment", () => Json(ViewJson("v_json_assessment", "[]")));
app.MapGet("/api/taskfactory", () => Json(ViewJson("v_json_taskfactory", "{}")));

app.MapGet("/api/impact/{nodeKey}", (string nodeKey) =>
{
    using var con = Open();
    string J(string sql)
    {
        using var c = con.CreateCommand(); c.CommandText = sql; c.Parameters.AddWithValue("$k", nodeKey);
        var r = c.ExecuteScalar(); return r is null or DBNull ? "[]" : (string)r;
    }
    var direct = J(@"SELECT json_group_array(json_object('type',sn.node_type,'label',sn.label,'key',sn.node_key,'rel',e.relationship_type))
        FROM graph_edge e JOIN graph_node tn ON tn.node_id=e.target_node_id JOIN graph_node sn ON sn.node_id=e.source_node_id
        WHERE tn.node_key=$k AND e.relationship_type IN ('USES','WRITES','EXECUTES','REFERENCES') ORDER BY sn.node_type,sn.label;");
    var grouped = J(@"WITH RECURSIVE up(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.source_node_id,up.depth+1 FROM up JOIN graph_edge e ON e.target_node_id=up.node_id WHERE up.depth<10)
        SELECT json_group_array(json_object('type',t,'count',cnt,'items',items)) FROM (
            SELECT n.node_type AS t, COUNT(DISTINCT n.node_key) AS cnt, json_group_array(DISTINCT n.label) AS items
            FROM up JOIN graph_node n ON n.node_id=up.node_id WHERE up.depth>0 GROUP BY n.node_type);");
    var business = J(@"WITH RECURSIVE up(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.source_node_id,up.depth+1 FROM up JOIN graph_edge e ON e.target_node_id=up.node_id WHERE up.depth<12)
        SELECT json_group_array(json_object('type',n.node_type,'label',n.label))
        FROM (SELECT DISTINCT node_id FROM up) u JOIN graph_node n ON n.node_id=u.node_id WHERE n.node_type IN ('Application','Capability');");
    var concerns = J(@"WITH RECURSIVE up(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.source_node_id,up.depth+1 FROM up JOIN graph_edge e ON e.target_node_id=up.node_id
                  WHERE up.depth<12 AND e.relationship_type IN ('USES','WRITES','EXECUTES','REFERENCES','CONTAINS','DEPLOYS','REALIZES'))
        SELECT json_group_array(json_object('concern',cn.label,'category',substr(cn.node_key,9,instr(substr(cn.node_key,9),':')-1),'on',tn.node_type,'onLabel',tn.label))
        FROM graph_edge e JOIN graph_node cn ON cn.node_id=e.source_node_id AND cn.node_type='Concern'
        JOIN graph_node tn ON tn.node_id=e.target_node_id
        WHERE e.relationship_type='APPLIES_TO' AND e.target_node_id IN (SELECT node_id FROM up);");
    var sub = J(@"WITH RECURSIVE up(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.source_node_id,up.depth+1 FROM up JOIN graph_edge e ON e.target_node_id=up.node_id WHERE up.depth<10)
        SELECT json_object('focus',$k,
            'nodes',(SELECT json_group_array(json_object('id',n.node_key,'type',n.node_type,'label',n.label))
                FROM (SELECT node_id FROM up UNION SELECT e2.source_node_id FROM graph_edge e2 WHERE e2.relationship_type='APPLIES_TO' AND e2.target_node_id IN (SELECT node_id FROM up)) u
                JOIN graph_node n ON n.node_id=u.node_id),
            'links',(SELECT json_group_array(json_object('source',sn.node_key,'target',tn.node_key,'type',e.relationship_type))
                FROM graph_edge e JOIN graph_node sn ON sn.node_id=e.source_node_id JOIN graph_node tn ON tn.node_id=e.target_node_id
                WHERE (e.source_node_id IN (SELECT node_id FROM up) AND e.target_node_id IN (SELECT node_id FROM up))
                   OR (e.relationship_type='APPLIES_TO' AND e.target_node_id IN (SELECT node_id FROM up))));");
    return Json("{\"focus\":" + System.Text.Json.JsonSerializer.Serialize(nodeKey) +
        ",\"direct\":" + direct + ",\"grouped\":" + grouped + ",\"business\":" + business +
        ",\"concerns\":" + concerns + ",\"subgraph\":" + sub + "}");
});

app.MapGet("/api/impact/site/{nodeKey}", (string nodeKey) =>
{
    using var con = Open();
    string J(string sql) { using var c = con.CreateCommand(); c.CommandText = sql; c.Parameters.AddWithValue("$k", nodeKey);
        var r = c.ExecuteScalar(); return r is null or DBNull ? "[]" : (string)r; }
    var hosted = J(@"WITH RECURSIVE down(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.target_node_id,down.depth+1 FROM down JOIN graph_edge e ON e.source_node_id=down.node_id
                  WHERE e.relationship_type IN ('CONTAINS','HOSTS') AND down.depth<6)
        SELECT json_group_array(json_object('type',n.node_type,'label',n.label,'key',n.node_key))
        FROM down JOIN graph_node n ON n.node_id=down.node_id WHERE down.depth>0;");
    var business = J(@"WITH RECURSIVE down(node_id,depth) AS (
            SELECT node_id,0 FROM graph_node WHERE node_key=$k
            UNION SELECT e.target_node_id,down.depth+1 FROM down JOIN graph_edge e ON e.source_node_id=down.node_id
                  WHERE e.relationship_type IN ('CONTAINS','HOSTS') AND down.depth<6),
          up(node_id,depth) AS (
            SELECT node_id,0 FROM down WHERE node_id IN (SELECT node_id FROM graph_node WHERE node_type='Database')
            UNION SELECT e.source_node_id,up.depth+1 FROM up JOIN graph_edge e ON e.target_node_id=up.node_id
                  WHERE e.relationship_type IN ('DEPLOYS','REALIZES','USES','WRITES','EXECUTES') AND up.depth<10)
        SELECT json_group_array(json_object('type',n.node_type,'label',n.label))
        FROM (SELECT DISTINCT node_id FROM up) u JOIN graph_node n ON n.node_id=u.node_id WHERE n.node_type IN ('Application','Capability');");
    return Json("{\"focus\":" + System.Text.Json.JsonSerializer.Serialize(nodeKey) +
        ",\"hosted\":" + hosted + ",\"business\":" + business + "}");
});

app.MapGet("/api/search", (string? q) =>
{
    var term = (q ?? "").Trim(); if (term.Length < 2) return Json("[]");
    var like = "%" + term + "%";
    return Json(JsonScalar(@"
        SELECT json_group_array(json_object('kind',kind,'server',server,'db',db,'name',name,'detail',detail,'id',id,'nodeKey',nodeKey)) FROM (
            SELECT 'object' AS kind,s.name AS server,d.name AS db,o.schema_name||'.'||o.object_name AS name,o.object_type AS detail,o.object_id AS id,
                   'obj:'||s.name||'.'||d.name||'.'||o.schema_name||'.'||o.object_name AS nodeKey
            FROM db_object o JOIN database d ON d.database_id=o.database_id JOIN server s ON s.server_id=d.server_id WHERE o.object_name LIKE $q
            UNION ALL
            SELECT 'application',NULL,NULL,a.name,a.lifecycle,a.application_id,'app:'||a.name FROM application a WHERE a.name LIKE $q
            UNION ALL
            SELECT 'capability',NULL,NULL,c.name,c.domain,c.capability_id,'cap:'||c.name FROM capability c WHERE c.name LIKE $q
            UNION ALL
            SELECT 'report',s.name,d.name,r.path,r.item_type,r.ssrs_report_id,NULL FROM ssrs_report r JOIN database d ON d.database_id=r.database_id JOIN server s ON s.server_id=d.server_id WHERE r.path LIKE $q OR r.name LIKE $q
            UNION ALL
            SELECT 'package',s.name,NULL,p.qualified_name,p.storage,p.ssis_package_id,'pkg:'||s.name||':'||p.qualified_name FROM ssis_package p JOIN server s ON s.server_id=p.server_id WHERE p.name LIKE $q
            UNION ALL
            SELECT 'job',s.name,NULL,j.name,j.last_run_status,j.agent_job_id,'job:'||s.name||':'||j.name FROM agent_job j JOIN server s ON s.server_id=j.server_id WHERE j.name LIKE $q
            LIMIT 100);", "[]", ("$q", like)));
});

app.MapGet("/healthz", () => Results.Ok(new { ok = true, store = StorePath(), exists = File.Exists(StorePath()) }));
app.UseDefaultFiles();
app.UseStaticFiles();
Console.WriteLine($"Estate Dashboard reading store: {StorePath()}");
app.Run();
