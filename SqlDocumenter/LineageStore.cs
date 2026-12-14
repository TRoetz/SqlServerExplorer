using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace SqlDocumenter;
public sealed class LineageStore : IDisposable
{
    private readonly SqliteConnection _con;
    private long _snapshotId;
    private long _serverId;
    private string _serverName = "";
    public LineageStore(string dbPath)
    {
        _con = new SqliteConnection($"Data Source={dbPath}");
        _con.Open();
        using (var p = _con.CreateCommand()) { p.CommandText = "PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL;"; p.ExecuteNonQuery(); }
        EnsureSchema();
    }
    private void EnsureSchema()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "schema.sql");
        var ddl = File.Exists(path) ? File.ReadAllText(path) : EmbeddedSchema.Ddl;
        using var cmd = _con.CreateCommand(); cmd.CommandText = ddl; cmd.ExecuteNonQuery();
        // [v3] guarded ALTERs so pre-v3 stores upgrade cleanly.
        TryAddColumn("ssis_package", "uses_task_factory", "INTEGER DEFAULT 0");
        TryAddColumn("ssis_package", "criticality", "TEXT");
    }
    private void TryAddColumn(string table, string col, string decl)
    {
        try { using var c = _con.CreateCommand(); c.CommandText = $"ALTER TABLE {table} ADD COLUMN {col} {decl};"; c.ExecuteNonQuery(); }
        catch (SqliteException) { /* already exists */ }
    }
    public void Save(ServerInfo server, string? toolVersion = "1.0")
    {
        using var tx = _con.BeginTransaction();
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss");
        _snapshotId = Scalar("INSERT INTO snapshot(taken_at,server_name,tool_version) VALUES($t,$s,$v); SELECT last_insert_rowid();",
            ("$t", now), ("$s", server.ServerName), ("$v", (object?)toolVersion ?? DBNull.Value));
        _serverId = UpsertServer(server, now);
        _serverName = server.ServerName;
        if (!string.IsNullOrWhiteSpace(server.HostName) || !string.IsNullOrWhiteSpace(server.IpAddress))
            Exec(@"INSERT INTO server_host(server_name,host_name,ip_address) VALUES($s,$h,$ip)
                   ON CONFLICT(server_name) DO UPDATE SET host_name=COALESCE(excluded.host_name,host_name),
                       ip_address=COALESCE(excluded.ip_address,ip_address);",
                ("$s", server.ServerName), ("$h", (object?)server.HostName ?? DBNull.Value), ("$ip", (object?)server.IpAddress ?? DBNull.Value));
        foreach (var db in server.Databases)
        {
            var dbId = UpsertDatabase(_serverId, db, now);
            if (db.AccessError is not null) continue;
            foreach (var t in db.Tables) SaveObject(dbId, t, "Table", now);
            foreach (var v in db.Views) SaveObject(dbId, v, "View", now);
            foreach (var p in db.Procedures) SaveRoutine(dbId, db.Name, p, "Procedure", now);
            foreach (var f in db.Functions) SaveRoutine(dbId, db.Name, f, "Function", now);
            if (db.Ssrs is not null) SaveSsrs(db.Ssrs, dbId, server.ServerName, now);
        }
        if (server.Ssis is not null) SaveSsis(server.Ssis, server.ServerName, now);
        if (server.Agent is not null) SaveAgent(server.Agent, server.ServerName, now);
        tx.Commit();
    }
    private long UpsertServer(ServerInfo s, string now) => Scalar(@"
        INSERT INTO server(name,edition,product_version,product_level,collation,host_name,ip_address,first_seen,last_seen)
        VALUES($n,$e,$v,$pl,$col,$h,$ip,$now,$now)
        ON CONFLICT(name) DO UPDATE SET last_seen=$now,edition=excluded.edition,product_version=excluded.product_version,
            product_level=excluded.product_level,collation=excluded.collation,host_name=excluded.host_name,ip_address=excluded.ip_address;
        SELECT server_id FROM server WHERE name=$n;",
        ("$n", s.ServerName), ("$e", (object?)s.Edition ?? DBNull.Value), ("$v", (object?)s.ProductVersion ?? DBNull.Value),
        ("$pl", (object?)s.ProductLevel ?? DBNull.Value), ("$col", (object?)s.Collation ?? DBNull.Value),
        ("$h", (object?)s.HostName ?? DBNull.Value), ("$ip", (object?)s.IpAddress ?? DBNull.Value), ("$now", now));
    private long UpsertDatabase(long serverId, DatabaseInfo db, string now) => Scalar(@"
        INSERT INTO database(server_id,name,owner,create_date,collation,recovery_model,compatibility_level,size_mb,is_ssrs_catalog,access_error,first_seen,last_seen)
        VALUES($s,$n,$o,$cd,$col,$rm,$cl,$sz,$ssrs,$err,$now,$now)
        ON CONFLICT(server_id,name) DO UPDATE SET last_seen=$now,owner=excluded.owner,size_mb=excluded.size_mb,recovery_model=excluded.recovery_model,compatibility_level=excluded.compatibility_level,is_ssrs_catalog=excluded.is_ssrs_catalog,access_error=excluded.access_error;
        SELECT database_id FROM database WHERE server_id=$s AND name=$n;",
        ("$s", serverId), ("$n", db.Name), ("$o", (object?)db.Owner ?? DBNull.Value),
        ("$cd", (object?)db.CreateDate?.ToString("yyyy-MM-dd") ?? DBNull.Value), ("$col", (object?)db.Collation ?? DBNull.Value),
        ("$rm", (object?)db.RecoveryModel ?? DBNull.Value), ("$cl", (object?)db.CompatibilityLevel ?? DBNull.Value),
        ("$sz", (object?)(double)db.SizeMb ?? DBNull.Value), ("$ssrs", db.Ssrs is not null ? 1 : 0),
        ("$err", (object?)db.AccessError ?? DBNull.Value), ("$now", now));
    private long UpsertObject(long dbId, string schema, string name, string type, long? rows, decimal? size, string? desc, DateTime? modified, string? definition, string now) => Scalar(@"
        INSERT INTO db_object(database_id,schema_name,object_name,object_type,row_count,size_mb,description,modified,definition,first_seen,last_seen)
        VALUES($d,$s,$o,$t,$rc,$sz,$desc,$mod,$def,$now,$now)
        ON CONFLICT(database_id,schema_name,object_name) DO UPDATE SET last_seen=$now,object_type=excluded.object_type,row_count=excluded.row_count,size_mb=excluded.size_mb,description=excluded.description,modified=excluded.modified,definition=excluded.definition;
        SELECT object_id FROM db_object WHERE database_id=$d AND schema_name=$s AND object_name=$o;",
        ("$d", dbId), ("$s", schema), ("$o", name), ("$t", type), ("$rc", (object?)rows ?? DBNull.Value),
        ("$sz", (object?)(size.HasValue ? (double)size.Value : (object?)null) ?? DBNull.Value), ("$desc", (object?)desc ?? DBNull.Value),
        ("$mod", (object?)modified?.ToString("yyyy-MM-dd") ?? DBNull.Value), ("$def", (object?)definition ?? DBNull.Value), ("$now", now));
    private void SaveObject(long dbId, SchemaObjectInfo o, string type, string now)
    {
        var objId = UpsertObject(dbId, o.Schema, o.Name, type, o.RowCount, o.DataSizeMb, o.Description, null, null, now);
        foreach (var c in o.Columns)
            Exec(@"INSERT INTO db_column(object_id,ordinal,name,data_type,is_nullable,is_identity,is_computed,is_primary_key,default_definition,description)
                   VALUES($o,$ord,$n,$dt,$nl,$id,$cp,$pk,$def,$desc)
                   ON CONFLICT(object_id,name) DO UPDATE SET data_type=excluded.data_type,is_nullable=excluded.is_nullable,is_identity=excluded.is_identity,is_computed=excluded.is_computed,is_primary_key=excluded.is_primary_key,default_definition=excluded.default_definition,description=excluded.description;",
                ("$o", objId), ("$ord", c.Ordinal), ("$n", c.Name), ("$dt", c.DataType), ("$nl", c.IsNullable ? 1 : 0),
                ("$id", c.IsIdentity ? 1 : 0), ("$cp", c.IsComputed ? 1 : 0), ("$pk", c.IsPrimaryKey ? 1 : 0),
                ("$def", (object?)c.DefaultDefinition ?? DBNull.Value), ("$desc", (object?)c.Description ?? DBNull.Value));
        foreach (var i in o.Indexes)
            Exec(@"INSERT INTO db_index(object_id,name,type,is_primary_key,is_unique,key_columns,included_columns)
                   VALUES($o,$n,$t,$pk,$u,$k,$inc)
                   ON CONFLICT(object_id,name) DO UPDATE SET type=excluded.type,is_primary_key=excluded.is_primary_key,is_unique=excluded.is_unique,key_columns=excluded.key_columns,included_columns=excluded.included_columns;",
                ("$o", objId), ("$n", i.Name), ("$t", i.Type), ("$pk", i.IsPrimaryKey ? 1 : 0), ("$u", i.IsUnique ? 1 : 0),
                ("$k", i.KeyColumns), ("$inc", (object?)i.IncludedColumns ?? DBNull.Value));
        foreach (var fk in o.ForeignKeys)
            Exec(@"INSERT INTO db_foreign_key(object_id,name,columns,referenced_table,referenced_columns,delete_action,update_action)
                   VALUES($o,$n,$c,$rt,$rc,$da,$ua)
                   ON CONFLICT(object_id,name) DO UPDATE SET columns=excluded.columns,referenced_table=excluded.referenced_table,referenced_columns=excluded.referenced_columns,delete_action=excluded.delete_action,update_action=excluded.update_action;",
                ("$o", objId), ("$n", fk.Name), ("$c", fk.Columns), ("$rt", fk.ReferencedTable), ("$rc", fk.ReferencedColumns),
                ("$da", fk.DeleteAction), ("$ua", fk.UpdateAction));
    }
    private void SaveRoutine(long dbId, string dbName, RoutineInfo r, string type, string now)
    {
        var objId = UpsertObject(dbId, r.Schema, r.Name, type, null, null, r.Description, r.Modified, r.Definition, now);
        foreach (var p in r.Parameters)
            Exec(@"INSERT INTO routine_parameter(object_id,ordinal,name,data_type,is_output) VALUES($o,$ord,$n,$dt,$out)
                   ON CONFLICT(object_id,name) DO UPDATE SET data_type=excluded.data_type,is_output=excluded.is_output;",
                ("$o", objId), ("$ord", 0), ("$n", p.Name), ("$dt", p.DataType), ("$out", p.IsOutput ? 1 : 0));
        if (!string.IsNullOrWhiteSpace(r.Definition))
        {
            var access = RdlParser.ExtractObjectAccess(r.Definition!);
            if (access.Count > 0)
            {
                var selfKey = $"obj:{_serverName}.{dbName}.{r.Schema}.{r.Name}";
                var consumerId = UpsertConsumer(type, selfKey, dbName, now);
                var ctxId = UpsertContext(consumerId, r.FullName, type, r.Definition);
                foreach (var (obj, acc) in access)
                {
                    if (obj.Equals(r.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                    AddObjectRef(ctxId, obj, _serverName, dbName, acc);
                }
            }
        }
    }
    private long UpsertConsumer(string type, string name, string? parent, string now) => Scalar(@"
        INSERT INTO consumer(server_id,consumer_type,name,parent_name,first_seen,last_seen) VALUES($srv,$t,$n,$p,$now,$now)
        ON CONFLICT(server_id,consumer_type,name) DO UPDATE SET last_seen=$now,parent_name=excluded.parent_name;
        SELECT consumer_id FROM consumer WHERE server_id=$srv AND consumer_type=$t AND name=$n;",
        ("$srv", _serverId), ("$t", type), ("$n", name), ("$p", (object?)parent ?? DBNull.Value), ("$now", now));
    private long UpsertContext(long consumerId, string? ctxName, string? cmdType, string? cmdText) => Scalar(@"
        INSERT INTO query_context(consumer_id,context_name,command_type,command_text,command_hash,snapshot_id) VALUES($c,$n,$ct,$txt,$h,$snap)
        ON CONFLICT(consumer_id,context_name,command_hash) DO UPDATE SET snapshot_id=$snap,command_text=excluded.command_text;
        SELECT context_id FROM query_context WHERE consumer_id=$c AND context_name=$n AND command_hash=$h;",
        ("$c", consumerId), ("$n", (object?)ctxName ?? DBNull.Value), ("$ct", (object?)cmdType ?? DBNull.Value),
        ("$txt", (object?)cmdText ?? DBNull.Value), ("$h", Hash(cmdText)), ("$snap", _snapshotId));
    private void AddObjectRef(long ctx, string fullRef, string? server, string? defaultDb, string access)
    {
        var parts = fullRef.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().Trim('[', ']', '"')).ToArray();
        string? db = defaultDb, schema = null, obj;
        switch (parts.Length)
        {
            case 1: obj = parts[0]; break;
            case 2: schema = parts[0]; obj = parts[1]; break;
            case 3: db = parts[0]; schema = parts[1]; obj = parts[2]; break;
            default: db = parts[^3]; schema = parts[^2]; obj = parts[^1]; break;
        }
        Exec(@"INSERT INTO object_ref(context_id,server_name,database_name,schema_name,object_name,full_ref,access_type)
               VALUES($ctx,$srv,$db,$sch,$obj,$full,$acc);",
            ("$ctx", ctx), ("$srv", (object?)server ?? DBNull.Value), ("$db", (object?)db ?? DBNull.Value),
            ("$sch", (object?)schema ?? DBNull.Value), ("$obj", obj), ("$full", fullRef), ("$acc", access));
    }
    private void SaveSsrs(SsrsCatalogInfo ssrs, long dbId, string server, string now)
    {
        foreach (var rpt in ssrs.Reports)
        {
            var reportId = Scalar(@"INSERT INTO ssrs_report(database_id,path,name,item_type,hidden,description,modified_by,modified_date)
                VALUES($d,$p,$n,$t,$h,$desc,$mb,$md)
                ON CONFLICT(database_id,path) DO UPDATE SET name=excluded.name,item_type=excluded.item_type,hidden=excluded.hidden,description=excluded.description,modified_by=excluded.modified_by,modified_date=excluded.modified_date;
                SELECT ssrs_report_id FROM ssrs_report WHERE database_id=$d AND path=$p;",
                ("$d", dbId), ("$p", rpt.Path), ("$n", (object?)rpt.Name ?? DBNull.Value), ("$t", (object?)rpt.ItemType ?? DBNull.Value),
                ("$h", rpt.Hidden ? 1 : 0), ("$desc", (object?)rpt.Description ?? DBNull.Value), ("$mb", (object?)rpt.ModifiedBy ?? DBNull.Value),
                ("$md", (object?)rpt.ModifiedDate?.ToString("yyyy-MM-dd") ?? DBNull.Value));
            var consumerId = UpsertConsumer("Report", rpt.Path, null, now);
            foreach (var ds in rpt.Datasets)
            {
                Exec(@"INSERT INTO ssrs_dataset(ssrs_report_id,name,data_source,command_type,command_text,fields) VALUES($r,$n,$src,$ct,$txt,$f)
                       ON CONFLICT(ssrs_report_id,name) DO UPDATE SET data_source=excluded.data_source,command_type=excluded.command_type,command_text=excluded.command_text,fields=excluded.fields;",
                    ("$r", reportId), ("$n", ds.DatasetName), ("$src", (object?)ds.DataSourceName ?? DBNull.Value), ("$ct", ds.CommandType),
                    ("$txt", (object?)ds.CommandText ?? DBNull.Value), ("$f", string.Join(", ", ds.Fields)));
                var ctxId = UpsertContext(consumerId, ds.DatasetName, ds.CommandType, ds.CommandText);
                foreach (var obj in ds.ReferencedObjects) AddObjectRef(ctxId, obj, server, null, "Read");
            }
        }
        foreach (var d in ssrs.DataSources)
            Exec(@"INSERT INTO ssrs_datasource(database_id,path,name,provider,credential_retrieval,enabled) VALUES($d,$p,$n,$prov,$cr,$en)
                   ON CONFLICT(database_id,path) DO UPDATE SET name=excluded.name,provider=excluded.provider,credential_retrieval=excluded.credential_retrieval,enabled=excluded.enabled;",
                ("$d", dbId), ("$p", d.Path), ("$n", (object?)d.Name ?? DBNull.Value), ("$prov", (object?)d.Provider ?? DBNull.Value),
                ("$cr", (object?)d.CredentialRetrieval ?? DBNull.Value), ("$en", d.Enabled ? 1 : 0));
        foreach (var s in ssrs.Subscriptions)
            Exec(@"INSERT INTO ssrs_subscription(database_id,report_path,owner,delivery,last_status,last_run_time) VALUES($d,$p,$o,$del,$st,$lr)
                   ON CONFLICT(database_id,report_path,owner,delivery) DO UPDATE SET last_status=excluded.last_status,last_run_time=excluded.last_run_time;",
                ("$d", dbId), ("$p", (object?)s.ReportPath ?? DBNull.Value), ("$o", (object?)s.Owner ?? DBNull.Value),
                ("$del", (object?)s.DeliveryExtension ?? DBNull.Value), ("$st", (object?)s.LastStatus ?? DBNull.Value),
                ("$lr", (object?)s.LastRunTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value));
    }
    private void SaveSsis(SsisInfo ssis, string server, string now)
    {
        foreach (var pkg in ssis.Packages)
        {
            var pkgId = Scalar(@"INSERT INTO ssis_package(server_id,storage,folder,project,name,qualified_name,owner,description,last_deployed)
                VALUES($s,$st,$f,$pr,$n,$q,$o,$desc,$ld)
                ON CONFLICT(server_id,qualified_name) DO UPDATE SET owner=excluded.owner,description=excluded.description,last_deployed=excluded.last_deployed;
                SELECT ssis_package_id FROM ssis_package WHERE server_id=$s AND qualified_name=$q;",
                ("$s", _serverId), ("$st", pkg.Storage), ("$f", (object?)pkg.Folder ?? DBNull.Value), ("$pr", (object?)pkg.Project ?? DBNull.Value),
                ("$n", pkg.Name), ("$q", pkg.QualifiedName), ("$o", (object?)pkg.Owner ?? DBNull.Value), ("$desc", (object?)pkg.Description ?? DBNull.Value),
                ("$ld", (object?)(pkg.LastDeployed ?? pkg.Created)?.ToString("yyyy-MM-dd") ?? DBNull.Value));
            var consumerId = UpsertConsumer("SsisPackage", pkg.QualifiedName, pkg.Project, now);
            foreach (var c in pkg.Connections)
            {
                Exec(@"INSERT INTO ssis_connection(ssis_package_id,name,server,database_name,provider) VALUES($p,$n,$s,$d,$prov)
                       ON CONFLICT(ssis_package_id,name,server,database_name) DO NOTHING;",
                    ("$p", pkgId), ("$n", (object?)c.Name ?? DBNull.Value), ("$s", (object?)c.Server ?? DBNull.Value),
                    ("$d", (object?)c.Database ?? DBNull.Value), ("$prov", (object?)c.Provider ?? DBNull.Value));
                Exec(@"INSERT INTO connection(consumer_id,name,server,database_name,provider,snapshot_id) VALUES($c,$n,$s,$d,$p,$snap)
                       ON CONFLICT(consumer_id,name,server,database_name) DO NOTHING;",
                    ("$c", consumerId), ("$n", (object?)c.Name ?? DBNull.Value), ("$s", (object?)c.Server ?? DBNull.Value),
                    ("$d", (object?)c.Database ?? DBNull.Value), ("$p", (object?)c.Provider ?? DBNull.Value), ("$snap", _snapshotId));
            }
            // [v3] persist runtime components + Task Factory flag.
            foreach (var comp in pkg.Components)
                Exec(@"INSERT INTO ssis_component(ssis_package_id,name,kind,type_name,publisher,is_third_party,is_task_factory)
                       VALUES($p,$n,$k,$t,$pub,$tp,$tf)
                       ON CONFLICT(ssis_package_id,name,type_name) DO UPDATE SET publisher=excluded.publisher,is_third_party=excluded.is_third_party,is_task_factory=excluded.is_task_factory;",
                    ("$p", pkgId), ("$n", comp.Name), ("$k", comp.Kind), ("$t", comp.TypeName),
                    ("$pub", (object?)comp.Publisher ?? DBNull.Value), ("$tp", comp.IsThirdParty ? 1 : 0), ("$tf", comp.IsTaskFactory ? 1 : 0));
            if (pkg.UsesTaskFactory)
                Exec("UPDATE ssis_package SET uses_task_factory=1 WHERE ssis_package_id=$p;", ("$p", pkgId));
        }
        foreach (var e in ssis.RecentExecutions)
            Exec(@"INSERT INTO ssis_execution(consumer_id,folder_name,project_name,package_name,status,start_time,duration_sec,executed_as,server_name)
                   VALUES((SELECT consumer_id FROM consumer WHERE server_id=$srv AND consumer_type='SsisPackage' AND name LIKE '%'||$pkg),$f,$pr,$pk,$st,$start,$dur,$as,$server)
                   ON CONFLICT(server_name,folder_name,project_name,package_name,start_time) DO NOTHING;",
                ("$srv", _serverId), ("$pkg", e.PackageName), ("$f", e.FolderName), ("$pr", e.ProjectName), ("$pk", e.PackageName),
                ("$st", e.Status), ("$start", (object?)e.StartTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value),
                ("$dur", (object?)e.DurationSec ?? DBNull.Value), ("$as", (object?)e.ExecutedAs ?? DBNull.Value), ("$server", server));
    }
    private void SaveAgent(AgentInfo agent, string server, string now)
    {
        foreach (var job in agent.Jobs)
        {
            var jobId = Scalar(@"INSERT INTO agent_job(server_id,name,enabled,category,owner,description,last_run_status,last_run_time,last_run_duration_sec)
                VALUES($s,$n,$en,$cat,$o,$desc,$st,$lt,$dur)
                ON CONFLICT(server_id,name) DO UPDATE SET enabled=excluded.enabled,category=excluded.category,owner=excluded.owner,description=excluded.description,last_run_status=excluded.last_run_status,last_run_time=excluded.last_run_time,last_run_duration_sec=excluded.last_run_duration_sec;
                SELECT agent_job_id FROM agent_job WHERE server_id=$s AND name=$n;",
                ("$s", _serverId), ("$n", job.Name), ("$en", job.Enabled ? 1 : 0), ("$cat", (object?)job.Category ?? DBNull.Value),
                ("$o", (object?)job.Owner ?? DBNull.Value), ("$desc", (object?)job.Description ?? DBNull.Value), ("$st", (object?)job.LastRunStatus ?? DBNull.Value),
                ("$lt", (object?)job.LastRunTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? DBNull.Value), ("$dur", (object?)job.LastRunDurationSec ?? DBNull.Value));
            foreach (var step in job.Steps)
            {
                Exec(@"INSERT INTO agent_step(agent_job_id,step_id,step_name,subsystem,database_name,command,package_reference,package_source)
                       VALUES($j,$sid,$sn,$sub,$db,$cmd,$pref,$psrc)
                       ON CONFLICT(agent_job_id,step_id) DO UPDATE SET step_name=excluded.step_name,subsystem=excluded.subsystem,database_name=excluded.database_name,command=excluded.command,package_reference=excluded.package_reference,package_source=excluded.package_source;",
                    ("$j", jobId), ("$sid", step.StepId), ("$sn", step.StepName), ("$sub", step.Subsystem),
                    ("$db", (object?)step.DatabaseName ?? DBNull.Value), ("$cmd", (object?)step.Command ?? DBNull.Value),
                    ("$pref", (object?)step.PackageReference ?? DBNull.Value), ("$psrc", (object?)step.PackageSource ?? DBNull.Value));
                var consumerId = UpsertConsumer("AgentJobStep", $"{job.Name}\\{step.StepName}", job.Name, now);
                if (step.ReferencedObjects.Count > 0)
                {
                    var ctxId = UpsertContext(consumerId, step.StepName, "TSQL", step.Command);
                    var access = step.Command is not null && step.Command.IndexOf("EXEC", StringComparison.OrdinalIgnoreCase) >= 0 ? "Exec" : "Read";
                    foreach (var obj in step.ReferencedObjects) AddObjectRef(ctxId, obj, server, step.DatabaseName, access);
                }
                if (!string.IsNullOrWhiteSpace(step.DatabaseName))
                    Exec(@"INSERT INTO connection(consumer_id,name,server,database_name,provider,snapshot_id) VALUES($c,$n,$s,$d,'TSQL',$snap)
                           ON CONFLICT(consumer_id,name,server,database_name) DO NOTHING;",
                        ("$c", consumerId), ("$n", step.StepName), ("$s", server), ("$d", step.DatabaseName!), ("$snap", _snapshotId));
            }
            foreach (var sched in job.Schedules)
                Exec(@"INSERT INTO agent_schedule(agent_job_id,name,frequency,enabled) VALUES($j,$n,$f,$en)
                       ON CONFLICT(agent_job_id,name) DO UPDATE SET frequency=excluded.frequency,enabled=excluded.enabled;",
                    ("$j", jobId), ("$n", sched.Name), ("$f", sched.Frequency), ("$en", sched.Enabled ? 1 : 0));
            if (job.LastRunTime.HasValue)
                Exec(@"INSERT INTO agent_run(consumer_id,job_name,status,run_time,duration_sec,server_name) VALUES(NULL,$j,$s,$t,$d,$server)
                       ON CONFLICT(server_name,job_name,run_time) DO NOTHING;",
                    ("$j", job.Name), ("$s", (object?)job.LastRunStatus ?? DBNull.Value), ("$t", job.LastRunTime.Value.ToString("yyyy-MM-dd HH:mm:ss")),
                    ("$d", (object?)job.LastRunDurationSec ?? DBNull.Value), ("$server", server));
        }
    }
    public void ResolveReferences()
    {
        using var tx = _con.BeginTransaction();
        Exec(@"UPDATE object_ref SET database_name=(SELECT d.name FROM db_object o JOIN database d ON d.database_id=o.database_id WHERE o.object_name=object_ref.object_name GROUP BY o.object_name HAVING COUNT(DISTINCT d.name)=1 LIMIT 1)
               WHERE (database_name IS NULL OR database_name='') AND EXISTS(SELECT 1 FROM db_object o2 JOIN database d2 ON d2.database_id=o2.database_id WHERE o2.object_name=object_ref.object_name GROUP BY o2.object_name HAVING COUNT(DISTINCT d2.name)=1);");
        Exec(@"UPDATE object_ref SET resolved=1 WHERE EXISTS(SELECT 1 FROM db_object o JOIN database d ON d.database_id=o.database_id WHERE d.name=object_ref.database_name AND o.object_name=object_ref.object_name AND (object_ref.schema_name IS NULL OR o.schema_name=object_ref.schema_name));");
        tx.Commit();
    }
    public int ImportEa(string jsonPath)
    {
        if (!File.Exists(jsonPath)) throw new FileNotFoundException($"EA file not found: {jsonPath}");
        var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        int count = 0;
        using var tx = _con.BeginTransaction();
        var root = doc.RootElement;
        if (root.TryGetProperty("capabilities", out var caps))
            foreach (var c in caps.EnumerateArray())
            {
                Exec("INSERT INTO capability(name,parent_name,domain,description) VALUES($n,$p,$dm,$d) ON CONFLICT(name) DO UPDATE SET parent_name=excluded.parent_name,domain=excluded.domain,description=excluded.description;",
                    ("$n", Str(c, "name")), ("$p", (object?)StrN(c, "parent") ?? DBNull.Value), ("$dm", (object?)StrN(c, "domain") ?? DBNull.Value), ("$d", (object?)StrN(c, "description") ?? DBNull.Value));
                count++;
            }
        if (root.TryGetProperty("applications", out var apps))
            foreach (var a in apps.EnumerateArray())
            {
                Exec(@"INSERT INTO application(name,business_owner,technical_owner,lifecycle,investment_class,description,
                        value_stream,business_value,technical_health,security_posture,info_gov_status,integration_health,data_domains)
                    VALUES($n,$bo,$to,$lc,$ic,$d,$vs,$bv,$th,$sp,$ig,$ih,$dd)
                    ON CONFLICT(name) DO UPDATE SET business_owner=excluded.business_owner,technical_owner=excluded.technical_owner,
                        lifecycle=excluded.lifecycle,investment_class=excluded.investment_class,description=excluded.description,
                        value_stream=excluded.value_stream,business_value=excluded.business_value,technical_health=excluded.technical_health,
                        security_posture=excluded.security_posture,info_gov_status=excluded.info_gov_status,
                        integration_health=excluded.integration_health,data_domains=excluded.data_domains;",
                    ("$n", Str(a,"name")), ("$bo",(object?)StrN(a,"businessOwner")??DBNull.Value), ("$to",(object?)StrN(a,"technicalOwner")??DBNull.Value),
                    ("$lc",(object?)StrN(a,"lifecycle")??DBNull.Value), ("$ic",(object?)StrN(a,"investment")??DBNull.Value), ("$d",(object?)StrN(a,"description")??DBNull.Value),
                    ("$vs",(object?)StrN(a,"valueStream")??DBNull.Value), ("$bv",(object?)StrN(a,"businessValue")??DBNull.Value), ("$th",(object?)StrN(a,"technicalHealth")??DBNull.Value),
                    ("$sp",(object?)StrN(a,"securityPosture")??DBNull.Value), ("$ig",(object?)StrN(a,"infoGovStatus")??DBNull.Value),
                    ("$ih",(object?)StrN(a,"integrationHealth")??DBNull.Value), ("$dd",(object?)StrN(a,"dataDomains")??DBNull.Value));
                count++;
                var appId = Scalar("SELECT application_id FROM application WHERE name=$n;", ("$n", Str(a, "name")));
                if (a.TryGetProperty("capabilities", out var acs))
                    foreach (var capName in acs.EnumerateArray())
                    {
                        var capId = Scalar("SELECT capability_id FROM capability WHERE name=$n;", ("$n", capName.GetString() ?? ""));
                        if (capId == 0) { Exec("INSERT OR IGNORE INTO capability(name) VALUES($n);", ("$n", capName.GetString() ?? "")); capId = Scalar("SELECT capability_id FROM capability WHERE name=$n;", ("$n", capName.GetString() ?? "")); }
                        Exec("INSERT OR IGNORE INTO capability_application(capability_id,application_id) VALUES($c,$a);", ("$c", capId), ("$a", appId));
                    }
                if (a.TryGetProperty("databases", out var adb))
                    foreach (var dbName in adb.EnumerateArray())
                        Exec("INSERT OR IGNORE INTO application_database(application_id,database_id,database_name) VALUES($a,(SELECT database_id FROM database WHERE name=$d LIMIT 1),$d);",
                            ("$a", appId), ("$d", dbName.GetString() ?? ""));
            }
        if (root.TryGetProperty("concerns", out var concerns))
            foreach (var cc in concerns.EnumerateArray())
            {
                var cname = Str(cc, "name"); var cat = StrN(cc, "category") ?? "General";
                Exec("INSERT INTO concern(name,category,description,tool,parent_name) VALUES($n,$c,$d,$tool,$par) " +
                     "ON CONFLICT(category,name) DO UPDATE SET description=excluded.description,tool=excluded.tool,parent_name=excluded.parent_name;",
                    ("$n", cname), ("$c", cat), ("$d", (object?)StrN(cc, "description") ?? DBNull.Value),
                    ("$tool", (object?)StrN(cc, "tool") ?? DBNull.Value), ("$par", (object?)StrN(cc, "parent") ?? DBNull.Value));
                var concernId = Scalar("SELECT concern_id FROM concern WHERE category=$c AND name=$n;", ("$c", cat), ("$n", cname));
                count++;
                if (cc.TryGetProperty("appliesTo", out var targets))
                    foreach (var tgt in targets.EnumerateArray())
                    {
                        var ttype = StrN(tgt, "type") ?? "Application";
                        var tname = StrN(tgt, "name") ?? "";
                        var tdb = StrN(tgt, "database") ?? "";
                        if (string.IsNullOrWhiteSpace(tname)) continue;
                        Exec("INSERT OR IGNORE INTO concern_assignment(concern_id,target_type,target_name,database_name) VALUES($c,$tt,$tn,$td);",
                            ("$c", concernId), ("$tt", ttype), ("$tn", tname), ("$td", tdb));
                    }
            }
        if (root.TryGetProperty("infrastructure", out var infra) && infra.TryGetProperty("locations", out var locs))
            foreach (var loc in locs.EnumerateArray())
            {
                var locName = Str(loc, "name");
                Exec("INSERT INTO location(name,site_type,address,city,region,notes) VALUES($n,$st,$a,$c,$r,$no) " +
                     "ON CONFLICT(name) DO UPDATE SET site_type=excluded.site_type,city=excluded.city,region=excluded.region;",
                    ("$n", locName), ("$st",(object?)StrN(loc,"siteType")??DBNull.Value), ("$a",(object?)StrN(loc,"address")??DBNull.Value),
                    ("$c",(object?)StrN(loc,"city")??DBNull.Value), ("$r",(object?)StrN(loc,"region")??DBNull.Value), ("$no",(object?)StrN(loc,"notes")??DBNull.Value));
                count++;
                if (loc.TryGetProperty("racks", out var racks))
                    foreach (var rk in racks.EnumerateArray())
                    {
                        var rkName = Str(rk, "name");
                        Exec("INSERT OR IGNORE INTO rack(location_name,name,row_label,notes) VALUES($l,$n,$row,$no);",
                            ("$l", locName), ("$n", rkName), ("$row",(object?)StrN(rk,"row")??DBNull.Value), ("$no",(object?)StrN(rk,"notes")??DBNull.Value));
                        if (rk.TryGetProperty("hosts", out var hosts))
                            foreach (var h in hosts.EnumerateArray())
                            {
                                var hName = Str(h, "name");
                                Exec(@"INSERT INTO host(name,location_name,rack_name,ip_address,os,cpu_count,memory_gb,is_virtual,cluster,notes)
                                       VALUES($n,$l,$r,$ip,$os,$cpu,$mem,$v,$cl,$no)
                                       ON CONFLICT(name) DO UPDATE SET location_name=excluded.location_name,rack_name=excluded.rack_name,
                                           ip_address=excluded.ip_address,os=excluded.os,is_virtual=excluded.is_virtual,cluster=excluded.cluster;",
                                    ("$n", hName), ("$l", locName), ("$r", rkName), ("$ip",(object?)StrN(h,"ip")??DBNull.Value),
                                    ("$os",(object?)StrN(h,"os")??DBNull.Value), ("$cpu", h.TryGetProperty("cpu",out var cpu)?cpu.GetInt32():(object)DBNull.Value),
                                    ("$mem", h.TryGetProperty("memoryGb",out var mem)?mem.GetDouble():(object)DBNull.Value),
                                    ("$v", h.TryGetProperty("virtual",out var vv)&&vv.GetBoolean()?1:0),
                                    ("$cl",(object?)StrN(h,"cluster")??DBNull.Value), ("$no",(object?)StrN(h,"notes")??DBNull.Value));
                                if (h.TryGetProperty("servers", out var srvs))
                                    foreach (var sv in srvs.EnumerateArray())
                                        Exec(@"INSERT INTO server_host(server_name,host_name) VALUES($s,$h)
                                               ON CONFLICT(server_name) DO UPDATE SET host_name=excluded.host_name;",
                                            ("$s", sv.GetString() ?? ""), ("$h", hName));
                            }
                    }
            }
        // [v3] manual package assessments (Task Factory / business service / criticality / RTO).
        if (root.TryGetProperty("packageAssessments", out var pas))
            foreach (var pa in pas.EnumerateArray())
            {
                var qn = Str(pa, "package");
                Exec(@"INSERT INTO package_assessment(package_qualified_name,uses_task_factory,business_service,criticality,rto,notes)
                       VALUES($q,$tf,$bs,$cr,$rto,$no)
                       ON CONFLICT(package_qualified_name) DO UPDATE SET uses_task_factory=excluded.uses_task_factory,
                           business_service=excluded.business_service,criticality=excluded.criticality,rto=excluded.rto,notes=excluded.notes;",
                    ("$q", qn),
                    ("$tf", pa.TryGetProperty("usesTaskFactory", out var tf) && tf.GetBoolean() ? 1 : 0),
                    ("$bs", (object?)StrN(pa,"businessService") ?? DBNull.Value),
                    ("$cr", (object?)StrN(pa,"criticality") ?? DBNull.Value),
                    ("$rto", (object?)StrN(pa,"rto") ?? DBNull.Value),
                    ("$no", (object?)StrN(pa,"notes") ?? DBNull.Value));
                count++;
                Exec("UPDATE ssis_package SET uses_task_factory=MAX(uses_task_factory,$tf),criticality=COALESCE($cr,criticality) WHERE qualified_name=$q;",
                    ("$tf", pa.TryGetProperty("usesTaskFactory", out var tf2) && tf2.GetBoolean() ? 1 : 0),
                    ("$cr", (object?)StrN(pa,"criticality") ?? DBNull.Value), ("$q", qn));
            }
        tx.Commit();
        return count;
    }
    public void BuildGraph()
    {
        using var tx = _con.BeginTransaction();
        new GraphBuilder(_con).Build();
        tx.Commit();
    }
    public (int servers, int databases, int objects, int columns, int refs, int crossDb, int nodes, int edges) Summary()
    {
        return ((int)Scalar("SELECT COUNT(*) FROM server;"), (int)Scalar("SELECT COUNT(*) FROM database;"),
            (int)Scalar("SELECT COUNT(*) FROM db_object;"), (int)Scalar("SELECT COUNT(*) FROM db_column;"),
            (int)Scalar("SELECT COUNT(*) FROM object_ref;"), (int)Scalar("SELECT COUNT(*) FROM v_cross_db_join;"),
            (int)Scalar("SELECT COUNT(*) FROM graph_node;"), (int)Scalar("SELECT COUNT(*) FROM graph_edge;"));
    }
    private static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) ? (v.GetString() ?? "") : "";
    private static string? StrN(JsonElement e, string p) => e.TryGetProperty(p, out var v) ? v.GetString() : null;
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
    private static string Hash(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "∅";
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
    public void Dispose() => _con.Dispose();
}
