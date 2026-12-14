using System.Text;
namespace SqlDocumenter;
public sealed class MarkdownWriter
{
    private readonly bool _fullDoc;
    private readonly StringBuilder _sb = new();
    public MarkdownWriter(bool fullDoc = false) { _fullDoc = fullDoc; }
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
            if (_fullDoc)
            {
                foreach (var t in db.Tables) WriteTableFull(t);
            }
            else
            {
                _sb.AppendLine("| Table | Rows | Size (MB) | Columns |").AppendLine("|---|--:|--:|--:|");
                foreach (var t in db.Tables) _sb.AppendLine($"| {Esc(t.FullName)} | {t.RowCount:N0} | {t.DataSizeMb:N2} | {t.Columns.Count} |");
            }
            _sb.AppendLine();
        }
        if (db.Views.Count > 0)
        {
            _sb.AppendLine($"### Views ({db.Views.Count})").AppendLine();
            if (_fullDoc)
            {
                foreach (var v in db.Views) WriteTableFull(v);
            }
            else
            {
                _sb.AppendLine("| View | Columns |").AppendLine("|---|--:|");
                foreach (var v in db.Views) _sb.AppendLine($"| {Esc(v.FullName)} | {v.Columns.Count} |");
            }
            _sb.AppendLine();
        }
        if (db.Procedures.Count > 0 || db.Functions.Count > 0)
        {
            _sb.AppendLine($"### Stored Procedures & Functions ({db.Procedures.Count + db.Functions.Count})").AppendLine();
            foreach (var r in db.Procedures.Concat(db.Functions)) WriteRoutineFull(r);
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
    private void WriteTableFull(SchemaObjectInfo t)
    {
        _sb.AppendLine($"#### {Esc(t.FullName)}").AppendLine();
        if (!string.IsNullOrWhiteSpace(t.Description)) _sb.AppendLine($"> {Esc(t.Description)}").AppendLine();
        _sb.AppendLine($"Rows: {t.RowCount:N0} • Size: {t.DataSizeMb:N2} MB").AppendLine();
        if (t.Columns.Count > 0)
        {
            _sb.AppendLine("**Columns:**").AppendLine();
            _sb.AppendLine("| # | Column | Type | Nullable | Identity | Computed | PK | Default | Description |").AppendLine();
            _sb.AppendLine("|--:|---|---|:--:|:--:|:--:|:--:|---|---|");
            foreach (var c in t.Columns)
                _sb.AppendLine($"| {c.Ordinal} | {Esc(c.Name)} | {Esc(c.DataType)} | {(c.IsNullable ? "Y" : "N")} | {(c.IsIdentity ? "Y" : "N")} | {(c.IsComputed ? "Y" : "N")} | {(c.IsPrimaryKey ? "Y" : "N")} | {Esc(c.DefaultDefinition ?? "")} | {Esc(c.Description ?? "")} |");
            _sb.AppendLine();
        }
        if (t.Indexes.Count > 0)
        {
            _sb.AppendLine("**Indexes:**").AppendLine();
            _sb.AppendLine("| Index | Type | PK | Unique | Key columns | Included columns |").AppendLine("|---|---|:--:|:--:|---|---|");
            foreach (var i in t.Indexes)
                _sb.AppendLine($"| {Esc(i.Name)} | {Esc(i.Type)} | {(i.IsPrimaryKey ? "Y" : "N")} | {(i.IsUnique ? "Y" : "N")} | {Esc(i.KeyColumns)} | {Esc(i.IncludedColumns ?? "")} |");
            _sb.AppendLine();
        }
        if (t.ForeignKeys.Count > 0)
        {
            _sb.AppendLine("**Foreign keys:**").AppendLine();
            _sb.AppendLine("| FK | Columns | References | Delete | Update |").AppendLine("|---|---|---|---|---|");
            foreach (var fk in t.ForeignKeys)
                _sb.AppendLine($"| {Esc(fk.Name)} | {Esc(fk.Columns)} | {Esc(fk.ReferencedTable)}({Esc(fk.ReferencedColumns)}) | {Esc(fk.DeleteAction)} | {Esc(fk.UpdateAction)} |");
            _sb.AppendLine();
        }
    }
    private void WriteRoutineFull(RoutineInfo r)
    {
        _sb.AppendLine($"#### {Esc(r.FullName)} ({Esc(r.Type)})").AppendLine();
        if (!string.IsNullOrWhiteSpace(r.Description)) _sb.AppendLine($"> {Esc(r.Description)}").AppendLine();
        _sb.AppendLine($"Created: {r.Created:yyyy-MM-dd} • Modified: {r.Modified:yyyy-MM-dd}").AppendLine();
        if (r.Parameters.Count > 0)
        {
            _sb.AppendLine("**Parameters:**").AppendLine();
            _sb.AppendLine("| Parameter | Type | Output |").AppendLine("|---|---|:--:|");
            foreach (var p in r.Parameters)
                _sb.AppendLine($"| {Esc(p.Name)} | {Esc(p.DataType)} | {(p.IsOutput ? "Y" : "N")} |");
            _sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(r.Definition))
        {
            _sb.AppendLine("**Definition:**").AppendLine();
            _sb.AppendLine("```sql").AppendLine();
            _sb.AppendLine(r.Definition!.Trim());
            _sb.AppendLine("```").AppendLine();
        }
    }
    private static string Esc(string? s) => string.IsNullOrEmpty(s) ? "" : s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
