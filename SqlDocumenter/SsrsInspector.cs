using Microsoft.Data.SqlClient;
namespace SqlDocumenter;
public sealed class SsrsInspector
{
    public static async Task<bool> IsReportServerAsync(SqlConnection conn)
    {
        const string sql = "SELECT CASE WHEN OBJECT_ID('dbo.Catalog') IS NOT NULL AND OBJECT_ID('dbo.DataSource') IS NOT NULL AND OBJECT_ID('dbo.Subscriptions') IS NOT NULL THEN 1 ELSE 0 END;";
        await using var cmd = new SqlCommand(sql, conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) == 1;
    }
    public static async Task<SsrsCatalogInfo> InspectAsync(SqlConnection conn)
    {
        var ssrs = new SsrsCatalogInfo();
        await Safe(ssrs, "folders", () => Folders(conn, ssrs));
        await Safe(ssrs, "reports", () => Items(conn, ssrs));
        await Safe(ssrs, "data sources", () => DataSources(conn, ssrs));
        await Safe(ssrs, "subscriptions", () => Subscriptions(conn, ssrs));
        await Safe(ssrs, "execution log", () => ExecStats(conn, ssrs));
        await Safe(ssrs, "RDL", () => Rdl(conn, ssrs));
        return ssrs;
    }
    private static async Task Safe(SsrsCatalogInfo s, string what, Func<Task> a)
    { try { await a(); } catch (SqlException ex) { s.Notes.Add($"Could not read {what}: {ex.Message.Split('\n')[0]}"); } }
    private static async Task Folders(SqlConnection c, SsrsCatalogInfo s)
    { await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Catalog WHERE Type=1;", c); s.FolderCount = Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0); }
    private static async Task Items(SqlConnection c, SsrsCatalogInfo s)
    {
        const string sql = "SELECT c.Path,c.Name,c.Type,c.Hidden,c.Description,cu.UserName AS CreatedBy,c.CreationDate,mu.UserName AS ModifiedBy,c.ModifiedDate FROM dbo.Catalog c LEFT JOIN dbo.Users cu ON cu.UserID=c.CreatedByID LEFT JOIN dbo.Users mu ON mu.UserID=c.ModifiedByID WHERE c.Type IN (2,4,8) ORDER BY c.Path;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var type = r.GetInt32Or("Type");
            var item = new SsrsItemInfo { Path = r.GetStringOr("Path"), Name = r.GetStringOr("Name"), ItemType = Map(type), Hidden = r.GetBoolOr("Hidden"),
                Description = r.GetStringOrNull("Description"), CreatedBy = r.GetStringOrNull("CreatedBy"), CreationDate = r.GetDateTimeOrNull("CreationDate"),
                ModifiedBy = r.GetStringOrNull("ModifiedBy"), ModifiedDate = r.GetDateTimeOrNull("ModifiedDate") };
            if (type == 8) s.Datasets.Add(item); else s.Reports.Add(item);
        }
    }
    private static async Task DataSources(SqlConnection c, SsrsCatalogInfo s)
    {
        const string sql = "SELECT c.Path,c.Name,c.ModifiedDate,ds.Extension,ds.CredentialRetrieval,ds.Enabled FROM dbo.Catalog c LEFT JOIN dbo.DataSource ds ON ds.ItemID=c.ItemID WHERE c.Type=5 ORDER BY c.Path;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) s.DataSources.Add(new SsrsDataSourceInfo { Path = r.GetStringOr("Path"), Name = r.GetStringOr("Name"),
            Provider = r.GetStringOrNull("Extension"), CredentialRetrieval = Cred(r.GetValueOrNull("CredentialRetrieval")), Enabled = r.GetBoolOr("Enabled", true), ModifiedDate = r.GetDateTimeOrNull("ModifiedDate") });
    }
    private static async Task Subscriptions(SqlConnection c, SsrsCatalogInfo s)
    {
        const string sql = "SELECT c.Path AS ReportPath,u.UserName AS Owner,s.Description,s.DeliveryExtension,s.EventType,s.LastStatus,s.LastRunTime FROM dbo.Subscriptions s LEFT JOIN dbo.Catalog c ON c.ItemID=s.Report_OID LEFT JOIN dbo.Users u ON u.UserID=s.OwnerID ORDER BY c.Path;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) s.Subscriptions.Add(new SsrsSubscriptionInfo { ReportPath = r.GetStringOrNull("ReportPath") ?? "(unknown)", Owner = r.GetStringOrNull("Owner"),
            Description = r.GetStringOrNull("Description"), DeliveryExtension = r.GetStringOrNull("DeliveryExtension") ?? "(data-driven)", EventType = r.GetStringOrNull("EventType"),
            LastStatus = r.GetStringOrNull("LastStatus"), LastRunTime = r.GetDateTimeOrNull("LastRunTime") });
    }
    private static async Task ExecStats(SqlConnection c, SsrsCatalogInfo s)
    {
        const string sql = "SELECT TOP 20 ItemPath,COUNT(*) AS Executions,AVG(CAST(TimeDataRetrieval+TimeProcessing+TimeRendering AS bigint)) AS AvgMs,MAX(TimeStart) AS LastRun FROM dbo.ExecutionLog3 WHERE TimeStart>=DATEADD(day,-30,GETDATE()) AND ItemPath IS NOT NULL AND ItemPath<>'' GROUP BY ItemPath ORDER BY COUNT(*) DESC;";
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) s.RecentExecutions.Add(new SsrsExecutionStat { ItemPath = r.GetStringOr("ItemPath"), Executions = r.GetInt32Or("Executions"), AvgMs = r.GetInt64OrNull("AvgMs") ?? 0, LastRun = r.GetDateTimeOrNull("LastRun") });
    }
    private static async Task Rdl(SqlConnection c, SsrsCatalogInfo s)
    {
        const string sql = "SELECT c.Path, CAST(c.Content AS varbinary(max)) AS Content FROM dbo.Catalog c WHERE c.Type=2 AND c.Content IS NOT NULL;";
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = new SqlCommand(sql, c) { CommandTimeout = 120 })
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync()) { if (!r.IsDBNull(1)) map[r.GetStringOr("Path")] = (byte[])r["Content"]; }
        foreach (var rep in s.Reports)
        {
            if (!map.TryGetValue(rep.Path, out var content)) { if (rep.ItemType != "Linked Report") rep.RdlParseNote = "No RDL content."; continue; }
            var ds = RdlParser.Parse(content, out var note); rep.RdlParseNote = note; rep.Datasets.AddRange(ds);
        }
    }
    private static string Map(int t) => t switch { 1 => "Folder", 2 => "Report", 3 => "Resource", 4 => "Linked Report", 5 => "Data Source", 6 => "Report Model", 8 => "Shared Dataset", 13 => "Mobile Report / KPI", _ => $"Type {t}" };
    private static string Cred(object? v) => v is null ? "" : Convert.ToInt32(v) switch { 1 => "Prompt", 2 => "Stored", 3 => "Integrated", 4 => "None", _ => v.ToString() ?? "" };
}
