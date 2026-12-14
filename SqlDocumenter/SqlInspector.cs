using Microsoft.Data.SqlClient;
namespace SqlDocumenter;
public sealed class SqlInspector
{
    private readonly string _cs; private readonly bool _sys, _ssrs, _agent, _ssis;
    public SqlInspector(string cs, bool sys = false, bool ssrs = true, bool agent = true, bool ssis = true)
    { _cs = cs; _sys = sys; _ssrs = ssrs; _agent = agent; _ssis = ssis; }
    private string For(string db) => new SqlConnectionStringBuilder(_cs) { InitialCatalog = db }.ConnectionString;
    public async Task<ServerInfo> InspectAsync(IEnumerable<string>? filter = null)
    {
        var server = new ServerInfo();
        var f = filter?.Select(d => d.Trim()).Where(d => d.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await using (var c = new SqlConnection(For("master"))) { await c.OpenAsync(); await ServerInfoLoad(c, server); await Dbs(c, server, f); }
        foreach (var db in server.Databases)
        {
            try
            {
                await using var c = new SqlConnection(For(db.Name)); await c.OpenAsync();
                await TablesViews(c, db); await Columns(c, db); await Indexes(c, db); await Fks(c, db); await Routines(c, db);
                if (_ssrs && await SsrsInspector.IsReportServerAsync(c)) { Console.Error.WriteLine($"  * '{db.Name}' is an SSRS catalog."); db.Ssrs = await SsrsInspector.InspectAsync(c); }
            }
            catch (SqlException ex) { db.AccessError = ex.Message; Console.Error.WriteLine($"  ! Skipped '{db.Name}': {ex.Message.Split('\n')[0]}"); }
        }
        await Automation(server);
        return server;
    }
    private async Task Automation(ServerInfo server)
    {
        if (_agent) try { await using var m = new SqlConnection(For("msdb")); await m.OpenAsync(); if (await AgentInspector.IsAvailableAsync(m)) { Console.Error.WriteLine("  * Agent detected."); server.Agent = await AgentInspector.InspectAsync(m); } }
            catch (SqlException ex) { Console.Error.WriteLine($"  ! Agent skipped: {ex.Message.Split('\n')[0]}"); }
        if (_ssis) try
            {
                bool present; await using (var mm = new SqlConnection(For("master"))) { await mm.OpenAsync(); present = await SsisInspector.IsAvailableAsync(mm); }
                if (present)
                {
                    Console.Error.WriteLine("  * SSIS detected.");
                    SqlConnection? ssisdb = null;
                    try { var p = new SqlConnection(For("SSISDB")); await p.OpenAsync(); ssisdb = p; } catch (SqlException) { }
                    await using var m = new SqlConnection(For("msdb")); await m.OpenAsync();
                    server.Ssis = await SsisInspector.InspectAsync(ssisdb, m);
                    if (ssisdb is not null) await ssisdb.DisposeAsync();
                }
            }
            catch (SqlException ex) { Console.Error.WriteLine($"  ! SSIS skipped: {ex.Message.Split('\n')[0]}"); }
    }
    private static async Task ServerInfoLoad(SqlConnection c, ServerInfo s)
    {
        const string sql = @"
SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(256)) AS ServerName,
       CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS ProductVersion,
       CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(128)) AS ProductLevel,
       CAST(SERVERPROPERTY('Edition') AS nvarchar(256)) AS Edition,
       CAST(SERVERPROPERTY('Collation') AS nvarchar(256)) AS Collation,
       CAST(SERVERPROPERTY('MachineName') AS nvarchar(256)) AS MachineName,
       (SELECT TOP 1 CAST(local_net_address AS nvarchar(48))
          FROM sys.dm_exec_connections WHERE session_id = @@SPID) AS LocalNetAddress;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        if (await r.ReadAsync())
        {
            s.ServerName = r.GetStringOr("ServerName"); s.ProductVersion = r.GetStringOr("ProductVersion");
            s.ProductLevel = r.GetStringOr("ProductLevel"); s.Edition = r.GetStringOr("Edition"); s.Collation = r.GetStringOr("Collation");
            s.HostName = r.GetStringOrNull("MachineName"); s.IpAddress = r.GetStringOrNull("LocalNetAddress");
        }
    }
    private async Task Dbs(SqlConnection c, ServerInfo s, HashSet<string>? f)
    {
        const string sql = "SELECT d.name AS Name,SUSER_SNAME(d.owner_sid) AS Owner,d.create_date AS CreateDate,d.collation_name AS Collation,d.state_desc AS State,d.recovery_model_desc AS RecoveryModel,d.compatibility_level AS CompatibilityLevel FROM sys.databases d WHERE d.state=0 ORDER BY d.name;";
        var sys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "master", "model", "msdb", "tempdb" };
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var name = r.GetStringOr("Name"); if (!_sys && sys.Contains(name)) continue; if (f is not null && !f.Contains(name)) continue;
            s.Databases.Add(new DatabaseInfo { Name = name, Owner = r.GetStringOrNull("Owner"), CreateDate = r.GetDateTimeOrNull("CreateDate"), Collation = r.GetStringOrNull("Collation"),
                State = r.GetStringOrNull("State"), RecoveryModel = r.GetStringOrNull("RecoveryModel"), CompatibilityLevel = r.GetValueOrNull("CompatibilityLevel")?.ToString() });
        }
    }
    private async Task TablesViews(SqlConnection c, DatabaseInfo db)
    {
        const string sql = "SELECT s.name AS SchemaName,o.name AS ObjectName,o.type AS ObjectType,p.rows AS [RowCount],CAST(SUM(a.total_pages)*8.0/1024.0 AS decimal(18,2)) AS SizeMb,CAST(ep.value AS nvarchar(1024)) AS Description FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id LEFT JOIN sys.partitions p ON p.object_id=o.object_id AND p.index_id IN (0,1) LEFT JOIN sys.allocation_units a ON a.container_id=p.partition_id LEFT JOIN sys.extended_properties ep ON ep.major_id=o.object_id AND ep.minor_id=0 AND ep.name='MS_Description' WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 GROUP BY s.name,o.name,o.type,p.rows,CAST(ep.value AS nvarchar(1024)) ORDER BY s.name,o.name;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var obj = new SchemaObjectInfo { Schema = r.GetStringOr("SchemaName"), Name = r.GetStringOr("ObjectName"), Description = r.GetStringOrNull("Description"), RowCount = r.GetInt64OrNull("RowCount"), DataSizeMb = r.GetDecimalOrNull("SizeMb") };
            if (r.GetStringOr("ObjectType").Trim() == "U") db.Tables.Add(obj); else db.Views.Add(obj);
        }
        db.SizeMb = db.Tables.Sum(t => t.DataSizeMb ?? 0m);
    }
    private static async Task Columns(SqlConnection c, DatabaseInfo db)
    {
        const string sql = "SELECT s.name AS SchemaName,o.name AS ObjectName,col.column_id AS Ordinal,col.name AS ColumnName,t.name AS TypeName,col.max_length AS MaxLength,col.precision AS Precision,col.scale AS Scale,col.is_nullable AS IsNullable,col.is_identity AS IsIdentity,col.is_computed AS IsComputed,dc.definition AS DefaultDefinition,CASE WHEN pk.column_id IS NOT NULL THEN 1 ELSE 0 END AS IsPrimaryKey,CAST(ep.value AS nvarchar(1024)) AS Description FROM sys.columns col JOIN sys.objects o ON o.object_id=col.object_id JOIN sys.schemas s ON s.schema_id=o.schema_id JOIN sys.types t ON t.user_type_id=col.user_type_id LEFT JOIN sys.default_constraints dc ON dc.object_id=col.default_object_id LEFT JOIN sys.extended_properties ep ON ep.major_id=col.object_id AND ep.minor_id=col.column_id AND ep.name='MS_Description' LEFT JOIN (SELECT ic.object_id,ic.column_id FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id WHERE i.is_primary_key=1) pk ON pk.object_id=col.object_id AND pk.column_id=col.column_id WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY s.name,o.name,col.column_id;";
        var map = new Dictionary<string, SchemaObjectInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in db.Tables.Concat(db.Views)) map[o.FullName] = o;
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            if (!map.TryGetValue($"{r.GetStringOr("SchemaName")}.{r.GetStringOr("ObjectName")}", out var obj)) continue;
            obj.Columns.Add(new ColumnInfo { Ordinal = r.GetInt32Or("Ordinal"), Name = r.GetStringOr("ColumnName"),
                DataType = RenderType(r.GetStringOr("TypeName"), r.GetInt16Or("MaxLength"), r.GetByteOr("Precision"), r.GetByteOr("Scale")),
                IsNullable = r.GetBoolOr("IsNullable"), IsIdentity = r.GetBoolOr("IsIdentity"), IsComputed = r.GetBoolOr("IsComputed"),
                IsPrimaryKey = r.GetInt32Or("IsPrimaryKey") == 1, DefaultDefinition = r.GetStringOrNull("DefaultDefinition"), Description = r.GetStringOrNull("Description") });
        }
    }
    private static async Task Indexes(SqlConnection c, DatabaseInfo db)
    {
        const string sql = "SELECT s.name AS SchemaName,o.name AS ObjectName,i.name AS IndexName,i.type_desc AS IndexType,i.is_primary_key AS IsPrimaryKey,i.is_unique AS IsUnique,STUFF((SELECT ', '+col.name+CASE WHEN ic.is_descending_key=1 THEN ' DESC' ELSE '' END FROM sys.index_columns ic JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.is_included_column=0 ORDER BY ic.key_ordinal FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,'') AS KeyColumns,STUFF((SELECT ', '+col.name FROM sys.index_columns ic JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.is_included_column=1 ORDER BY ic.index_column_id FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,'') AS IncludedColumns FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id JOIN sys.schemas s ON s.schema_id=o.schema_id WHERE o.type='U' AND o.is_ms_shipped=0 AND i.type>0 ORDER BY s.name,o.name,i.index_id;";
        var map = new Dictionary<string, SchemaObjectInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in db.Tables) map[t.FullName] = t;
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            if (!map.TryGetValue($"{r.GetStringOr("SchemaName")}.{r.GetStringOr("ObjectName")}", out var obj)) continue;
            obj.Indexes.Add(new IndexInfo { Name = r.GetStringOrNull("IndexName") ?? "(unnamed)", Type = r.GetStringOr("IndexType"), IsPrimaryKey = r.GetBoolOr("IsPrimaryKey"), IsUnique = r.GetBoolOr("IsUnique"), KeyColumns = r.GetStringOrNull("KeyColumns") ?? "", IncludedColumns = r.GetStringOrNull("IncludedColumns") });
        }
    }
    private static async Task Fks(SqlConnection c, DatabaseInfo db)
    {
        const string sql = "SELECT s.name AS SchemaName,o.name AS ObjectName,fk.name AS FkName,STUFF((SELECT ', '+pc.name FROM sys.foreign_key_columns fkc JOIN sys.columns pc ON pc.object_id=fkc.parent_object_id AND pc.column_id=fkc.parent_column_id WHERE fkc.constraint_object_id=fk.object_id ORDER BY fkc.constraint_column_id FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,'') AS FkColumns,rs.name+'.'+ro.name AS ReferencedTable,STUFF((SELECT ', '+rc.name FROM sys.foreign_key_columns fkc JOIN sys.columns rc ON rc.object_id=fkc.referenced_object_id AND rc.column_id=fkc.referenced_column_id WHERE fkc.constraint_object_id=fk.object_id ORDER BY fkc.constraint_column_id FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,'') AS ReferencedColumns,fk.delete_referential_action_desc AS DeleteAction,fk.update_referential_action_desc AS UpdateAction FROM sys.foreign_keys fk JOIN sys.objects o ON o.object_id=fk.parent_object_id JOIN sys.schemas s ON s.schema_id=o.schema_id JOIN sys.objects ro ON ro.object_id=fk.referenced_object_id JOIN sys.schemas rs ON rs.schema_id=ro.schema_id ORDER BY s.name,o.name,fk.name;";
        var map = new Dictionary<string, SchemaObjectInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in db.Tables) map[t.FullName] = t;
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            if (!map.TryGetValue($"{r.GetStringOr("SchemaName")}.{r.GetStringOr("ObjectName")}", out var obj)) continue;
            obj.ForeignKeys.Add(new ForeignKeyInfo { Name = r.GetStringOr("FkName"), Columns = r.GetStringOrNull("FkColumns") ?? "", ReferencedTable = r.GetStringOr("ReferencedTable"), ReferencedColumns = r.GetStringOrNull("ReferencedColumns") ?? "", DeleteAction = r.GetStringOr("DeleteAction"), UpdateAction = r.GetStringOr("UpdateAction") });
        }
    }
    private static async Task Routines(SqlConnection c, DatabaseInfo db)
    {
        // PATCH v2: OBJECT_DEFINITION(o.object_id) captures the proc/function body.
        const string sql = "SELECT s.name AS SchemaName,o.name AS ObjectName,o.type_desc AS TypeDesc,o.create_date AS CreateDate,o.modify_date AS ModifyDate,CAST(ep.value AS nvarchar(1024)) AS Description,OBJECT_DEFINITION(o.object_id) AS Definition FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id LEFT JOIN sys.extended_properties ep ON ep.major_id=o.object_id AND ep.minor_id=0 AND ep.name='MS_Description' WHERE o.type IN ('P','FN','IF','TF','AF') AND o.is_ms_shipped=0 ORDER BY s.name,o.name;";
        var routines = new Dictionary<string, RoutineInfo>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 }) await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                var rt = new RoutineInfo { Schema = r.GetStringOr("SchemaName"), Name = r.GetStringOr("ObjectName"), Type = r.GetStringOr("TypeDesc"), Created = r.GetDateTimeOrNull("CreateDate"), Modified = r.GetDateTimeOrNull("ModifyDate"), Description = r.GetStringOrNull("Description"), Definition = r.GetStringOrNull("Definition") };
                routines[rt.FullName] = rt; if (rt.Type.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase)) db.Procedures.Add(rt); else db.Functions.Add(rt);
            }
        const string ps = "SELECT s.name AS SchemaName,o.name AS ObjectName,p.name AS ParamName,t.name AS TypeName,p.max_length AS MaxLength,p.precision AS Precision,p.scale AS Scale,p.is_output AS IsOutput FROM sys.parameters p JOIN sys.objects o ON o.object_id=p.object_id JOIN sys.schemas s ON s.schema_id=o.schema_id JOIN sys.types t ON t.user_type_id=p.user_type_id WHERE o.type IN ('P','FN','IF','TF','AF') AND o.is_ms_shipped=0 ORDER BY s.name,o.name,p.parameter_id;";
        await using (var cmd = new SqlCommand(ps, c)) await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!routines.TryGetValue($"{r.GetStringOr("SchemaName")}.{r.GetStringOr("ObjectName")}", out var rt)) continue;
                var name = r.GetStringOrNull("ParamName"); if (string.IsNullOrEmpty(name)) name = "(return value)";
                rt.Parameters.Add(new ParameterInfo { Name = name, DataType = RenderType(r.GetStringOr("TypeName"), r.GetInt16Or("MaxLength"), r.GetByteOr("Precision"), r.GetByteOr("Scale")), IsOutput = r.GetBoolOr("IsOutput") });
            }
    }
    private static string RenderType(string t, short ml, byte p, byte sc)
    {
        t = t.ToLowerInvariant();
        return t switch
        {
            "nvarchar" or "nchar" => $"{t}({(ml == -1 ? "max" : (ml / 2).ToString())})",
            "varchar" or "char" or "varbinary" or "binary" => $"{t}({(ml == -1 ? "max" : ml.ToString())})",
            "decimal" or "numeric" => $"{t}({p},{sc})",
            "datetime2" or "time" or "datetimeoffset" => sc > 0 ? $"{t}({sc})" : t,
            _ => t
        };
    }
}
