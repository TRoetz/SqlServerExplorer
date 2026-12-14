using System.Text;
namespace SqlDocumenter;
public sealed class MarkdownWriter
{
    private readonly StringBuilder _sb = new();
    public string Build(ServerInfo server)
    {
        _sb.Clear();
        _sb.AppendLine("# SQL Server Data Dictionary").AppendLine();
        _sb.AppendLine($"> Generated: {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine();
        _sb.AppendLine("## Server").AppendLine();
        _sb.AppendLine("| Property | Value |").AppendLine("|---|---|");
        _sb.AppendLine($"| Server name | {Esc(server.ServerName)} |");
        _sb.AppendLine($"| Host | {Esc(server.HostName)} |");
        _sb.AppendLine($"| IP address | {Esc(server.IpAddress)} |");
        _sb.AppendLine($"| Edition | {Esc(server.Edition)} |");
        _sb.AppendLine($"| Product version | {Esc(server.ProductVersion)} ({Esc(server.ProductLevel)}) |");
        _sb.AppendLine($"| Databases | {server.Databases.Count} |").AppendLine();
        _sb.AppendLine("## Databases").AppendLine();
        _sb.AppendLine("| Database | Tables | Views | Procs | Funcs | Size (MB) |").AppendLine("|---|--:|--:|--:|--:|--:|");
        foreach (var db in server.Databases)
            _sb.AppendLine($"| {Esc(db.Name)} | {db.Tables.Count} | {db.Views.Count} | {db.Procedures.Count} | {db.Functions.Count} | {db.SizeMb:N2} |");
        _sb.AppendLine();
        foreach (var db in server.Databases) WriteDb(db);
        if (server.Agent is not null) WriteAgent(server.Agent);
        if (server.Ssis is not null) WriteSsis(server.Ssis);
        return _sb.ToString();
    }
    private void WriteDb(DatabaseInfo db)
    {
        _sb.AppendLine("---").AppendLine().AppendLine($"## Database: {Esc(db.Name)}").AppendLine();
        if (db.AccessError is not null) { _sb.AppendLine($"> Metadata could not be read: {Esc(db.AccessError)}").AppendLine(); return; }
        _sb.AppendLine($"Owner: {Esc(db.Owner)} • Size: {db.SizeMb:N2} MB • Recovery: {Esc(db.RecoveryModel)}").AppendLine();
        if (db.Ssrs is not null && db.Ssrs.Reports.Count > 0)
        {
            _sb.AppendLine($"### SSRS Reports ({db.Ssrs.Reports.Count})").AppendLine();
            _sb.AppendLine("| Path | Type | Referenced objects |").AppendLine("|---|---|---|");
            foreach (var r in db.Ssrs.Reports)
                _sb.AppendLine($"| {Esc(r.Path)} | {Esc(r.ItemType)} | {Esc(string.Join(", ", r.ReferencedObjects))} |");
            _sb.AppendLine();
        }
        if (db.Tables.Count > 0)
        {
            _sb.AppendLine($"### Tables ({db.Tables.Count})").AppendLine();
            _sb.AppendLine("| Table | Rows | Size (MB) | Columns |").AppendLine("|---|--:|--:|--:|");
            foreach (var t in db.Tables) _sb.AppendLine($"| {Esc(t.FullName)} | {t.RowCount:N0} | {t.DataSizeMb:N2} | {t.Columns.Count} |");
            _sb.AppendLine();
        }
        if (db.Procedures.Count > 0)
        {
            _sb.AppendLine($"### Stored Procedures ({db.Procedures.Count})").AppendLine();
            foreach (var p in db.Procedures) _sb.AppendLine($"- {Esc(p.FullName)}");
            _sb.AppendLine();
        }
    }
    private void WriteAgent(AgentInfo a)
    {
        _sb.AppendLine("---").AppendLine().AppendLine("## SQL Server Agent Jobs").AppendLine();
        _sb.AppendLine("| Job | Enabled | Steps | Last run | Status |").AppendLine("|---|:--:|--:|---|---|");
        foreach (var j in a.Jobs) _sb.AppendLine($"| {Esc(j.Name)} | {(j.Enabled ? "Y" : "N")} | {j.Steps.Count} | {j.LastRunTime:yyyy-MM-dd HH:mm} | {Esc(j.LastRunStatus)} |");
        _sb.AppendLine();
    }
    private void WriteSsis(SsisInfo s)
    {
        _sb.AppendLine("---").AppendLine().AppendLine("## SSIS Packages").AppendLine();
        _sb.AppendLine("| Package | Storage | Target databases |").AppendLine("|---|---|---|");
        foreach (var p in s.Packages) _sb.AppendLine($"| {Esc(p.QualifiedName)} | {Esc(p.Storage)} | {Esc(string.Join(", ", p.ReferencedDatabases))} |");
        _sb.AppendLine();
    }
    private static string Esc(string? s) => string.IsNullOrEmpty(s) ? "" : s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
