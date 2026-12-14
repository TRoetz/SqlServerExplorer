using Microsoft.Data.SqlClient;
namespace SqlDocumenter;
public sealed class SsisInspector
{
    public static async Task<bool> IsAvailableAsync(SqlConnection c)
    {
        const string sql = "SELECT CASE WHEN DB_ID('SSISDB') IS NOT NULL THEN 1 WHEN OBJECT_ID('msdb.dbo.sysssispackages') IS NOT NULL AND EXISTS(SELECT 1 FROM msdb.dbo.sysssispackages) THEN 1 ELSE 0 END;";
        await using var cmd = new SqlCommand(sql, c); return Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) == 1;
    }
    public static async Task<SsisInfo> InspectAsync(SqlConnection? ssisdb, SqlConnection msdb)
    {
        var s = new SsisInfo();
        if (ssisdb is not null) { s.HasSsisDb = true; await Safe(s, "SSISDB packages", () => CatPkgs(ssisdb, s)); await Safe(s, "SSISDB conns", () => CatConns(ssisdb, s)); await Safe(s, "SSISDB exec", () => CatExec(ssisdb, s)); }
        await Safe(s, "MSDB packages", () => Msdb(msdb, s));
        return s;
    }
    private static async Task Safe(SsisInfo s, string what, Func<Task> a)
    { try { await a(); } catch (SqlException ex) { s.Notes.Add($"Could not read {what}: {ex.Message.Split('\n')[0]}"); } }
    private static async Task CatPkgs(SqlConnection c, SsisInfo s)
    {
        const string sql = "SELECT f.name AS FolderName,p.name AS ProjectName,pkg.name AS PackageName,p.last_deployed_time,p.deployed_by_name FROM catalog.folders f JOIN catalog.projects p ON p.folder_id=f.folder_id JOIN catalog.packages pkg ON pkg.project_id=p.project_id ORDER BY f.name,p.name,pkg.name;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) s.Packages.Add(new SsisPackageInfo { Storage = "SSISDB", Folder = r.GetStringOr("FolderName"), Project = r.GetStringOr("ProjectName"),
            Name = r.GetStringOr("PackageName"), LastDeployed = r.GetDateTimeOrNull("last_deployed_time"), Owner = r.GetStringOrNull("deployed_by_name") });
    }
    private static async Task CatConns(SqlConnection c, SsisInfo s)
    {
        const string sql = "SELECT f.name AS FolderName,p.name AS ProjectName,prm.object_name AS PackageName,prm.parameter_name,prm.design_default_value,prm.default_value FROM catalog.object_parameters prm JOIN catalog.projects p ON p.project_id=prm.project_id JOIN catalog.folders f ON f.folder_id=p.folder_id WHERE prm.parameter_name LIKE '%ConnectionString%' OR prm.parameter_name LIKE '%ServerName%' OR prm.parameter_name LIKE '%InitialCatalog%' OR prm.parameter_name LIKE '%Database%';";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var folder = r.GetStringOr("FolderName"); var project = r.GetStringOr("ProjectName"); var pkgName = r.GetStringOrNull("PackageName");
            var value = r.GetStringOrNull("default_value") ?? r.GetStringOrNull("design_default_value"); if (string.IsNullOrWhiteSpace(value)) continue;
            foreach (var pk in s.Packages.Where(pk => pk.Storage == "SSISDB" && pk.Folder == folder && pk.Project == project && (pkgName is null || pk.Name.Equals(pkgName, StringComparison.OrdinalIgnoreCase))))
            {
                var name = r.GetStringOr("parameter_name");
                pk.Connections.Add(new SsisConnectionInfo { Name = name, Raw = value, Server = Ex(value, "Data Source", "Server"),
                    Database = Ex(value, "Initial Catalog", "Database") ?? (name.Contains("Catalog", StringComparison.OrdinalIgnoreCase) || name.Contains("Database", StringComparison.OrdinalIgnoreCase) ? value : null) });
            }
        }
    }
    private static string? Ex(string v, params string[] keys)
    {
        if (!v.Contains('=')) return null;
        foreach (var key in keys) { var m = System.Text.RegularExpressions.Regex.Match(v, $@"(?:^|;)\s*{System.Text.RegularExpressions.Regex.Escape(key)}\s*=\s*([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase); if (m.Success) return m.Groups[1].Value.Trim(); }
        return null;
    }
    private static async Task CatExec(SqlConnection c, SsisInfo s)
    {
        const string sql = "SELECT TOP 50 e.folder_name,e.project_name,e.package_name,e.status,e.start_time,e.end_time,e.executed_as_name FROM catalog.executions e ORDER BY e.start_time DESC;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var start = r.GetDateTimeOrNull("start_time"); var end = r.GetDateTimeOrNull("end_time");
            s.RecentExecutions.Add(new SsisExecutionInfo { FolderName = r.GetStringOr("folder_name"), ProjectName = r.GetStringOr("project_name"), PackageName = r.GetStringOr("package_name"),
                Status = St(r.GetInt32Or("status")), StartTime = start, DurationSec = (start.HasValue && end.HasValue) ? (int)(end.Value - start.Value).TotalSeconds : null, ExecutedAs = r.GetStringOrNull("executed_as_name") });
        }
    }
    private static string St(int s) => s switch { 1 => "Created", 2 => "Running", 3 => "Canceled", 4 => "Failed", 5 => "Pending", 6 => "Ended unexpectedly", 7 => "Succeeded", 8 => "Stopping", 9 => "Completed", _ => $"Status {s}" };
    private static async Task Msdb(SqlConnection c, SsisInfo s)
    {
        await using (var ex = new SqlCommand("SELECT CASE WHEN OBJECT_ID('msdb.dbo.sysssispackages') IS NOT NULL THEN 1 ELSE 0 END;", c))
            if (Convert.ToInt32(await ex.ExecuteScalarAsync() ?? 0) != 1) return;
        const string sql = "SELECT f.foldername,p.name AS PackageName,p.description,SUSER_SNAME(p.ownersid) AS Owner,p.createdate,CAST(CAST(p.packagedata AS varbinary(max)) AS xml) AS PackageXml FROM msdb.dbo.sysssispackages p JOIN msdb.dbo.sysssispackagefolders f ON f.folderid=p.folderid WHERE p.packagetype IS NOT NULL ORDER BY f.foldername,p.name;";
        await using var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 }; await using var r = await cmd.ExecuteReaderAsync();
        int n = 0;
        while (await r.ReadAsync())
        {
            n++;
            var pkg = new SsisPackageInfo { Storage = "MSDB", Folder = r.GetStringOrNull("foldername"), Name = r.GetStringOr("PackageName"),
                Description = r.GetStringOrNull("description"), Owner = r.GetStringOrNull("Owner"), Created = r.GetDateTimeOrNull("createdate") };
            if (!r.IsDBNull(r.GetOrdinal("PackageXml")))
            {
                var xml = r.GetString(r.GetOrdinal("PackageXml"));
                var conns = DtsxParser.ParseConnections(xml, out var note); pkg.Connections.AddRange(conns); pkg.ParseNote = note;
                // [v3] runtime component / Task Factory detection.
                pkg.Components.AddRange(DtsxParser.ParseComponents(xml, out _));
            }
            s.Packages.Add(pkg);
        }
        s.HasMsdbPackages = n > 0;
    }
}
