using System.Text;
namespace SqlDocumenter;

/// <summary>
/// Writes a folder-per-database documentation structure with individual object files,
/// Mermaid ERD, and optional AI assessments for procedures/functions.
/// </summary>
public sealed class DocFolderWriter
{
    private readonly string _rootFolder;
    private readonly AiAssessmentService? _aiService;

    public DocFolderWriter(string rootFolder, AiAssessmentService? aiService = null)
    {
        _rootFolder = Path.GetFullPath(rootFolder);
        _aiService = aiService;
    }

    public async Task WriteAsync(ServerInfo server)
    {
        Directory.CreateDirectory(_rootFolder);

        // Write server-level overview
        await WriteServerOverview(server);

        foreach (var db in server.Databases)
        {
            var dbFolder = Path.Combine(_rootFolder, SanitizeFileName(db.Name));
            Directory.CreateDirectory(dbFolder);
            Console.Error.WriteLine($"  Writing database: {db.Name} -> {dbFolder}");
            await WriteDatabase(db, dbFolder);
        }

        // Write agent/SSIS if present
        if (server.Agent is not null) await WriteAgentSection(server.Agent);
        if (server.Ssis is not null) await WriteSsisSection(server.Ssis);
    }

    private async Task WriteServerOverview(ServerInfo server)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SQL Server Documentation");
        sb.AppendLine();
        sb.AppendLine($"> Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine("## Server Information");
        sb.AppendLine();
        sb.AppendLine("| Property | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Server name | {Esc(server.ServerName)} |");
        sb.AppendLine($"| Host | {Esc(server.HostName ?? "")} |");
        sb.AppendLine($"| IP address | {Esc(server.IpAddress ?? "")} |");
        sb.AppendLine($"| Edition | {Esc(server.Edition)} |");
        sb.AppendLine($"| Product version | {Esc(server.ProductVersion)} ({Esc(server.ProductLevel)}) |");
        sb.AppendLine($"| Databases | {server.Databases.Count} |");
        sb.AppendLine();
        sb.AppendLine("## Databases");
        sb.AppendLine();
        sb.AppendLine("| Database | Tables | Views | Procs | Funcs | Size (MB) |");
        sb.AppendLine("|---|--:|--:|--:|--:|--:|");
        foreach (var db in server.Databases)
            sb.AppendLine($"| [{db.Name}]({SanitizeFileName(db.Name)}/README.md) | {db.Tables.Count} | {db.Views.Count} | {db.Procedures.Count} | {db.Functions.Count} | {db.SizeMb:N2} |");

        await File.WriteAllTextAsync(Path.Combine(_rootFolder, "README.md"), sb.ToString());
    }

    private async Task WriteDatabase(DatabaseInfo db, string dbFolder)
    {
        // README with overview + ERD
        await WriteDbReadme(db, dbFolder);

        // Tables
        var tablesFolder = Path.Combine(dbFolder, "Tables");
        if (db.Tables.Count > 0)
        {
            Directory.CreateDirectory(tablesFolder);
            foreach (var t in db.Tables)
                await File.WriteAllTextAsync(Path.Combine(tablesFolder, $"{SanitizeFileName(t.FullName)}.md"), FormatTable(t));
        }

        // Views
        var viewsFolder = Path.Combine(dbFolder, "Views");
        if (db.Views.Count > 0)
        {
            Directory.CreateDirectory(viewsFolder);
            foreach (var v in db.Views)
                await File.WriteAllTextAsync(Path.Combine(viewsFolder, $"{SanitizeFileName(v.FullName)}.md"), FormatTable(v));
        }

        // Procedures
        var procsFolder = Path.Combine(dbFolder, "Procedures");
        if (db.Procedures.Count > 0)
        {
            Directory.CreateDirectory(procsFolder);
            foreach (var p in db.Procedures)
            {
                await File.WriteAllTextAsync(Path.Combine(procsFolder, $"{SanitizeFileName(p.FullName)}.md"), FormatRoutine(p));
                if (_aiService is not null)
                    await AssessRoutine(p, procsFolder, db);
            }
        }

        // Functions
        var funcsFolder = Path.Combine(dbFolder, "Functions");
        if (db.Functions.Count > 0)
        {
            Directory.CreateDirectory(funcsFolder);
            foreach (var f in db.Functions)
            {
                await File.WriteAllTextAsync(Path.Combine(funcsFolder, $"{SanitizeFileName(f.FullName)}.md"), FormatRoutine(f));
                if (_aiService is not null)
                    await AssessRoutine(f, funcsFolder, db);
            }
        }
    }

    private async Task WriteDbReadme(DatabaseInfo db, string dbFolder)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Database: {db.Name}");
        sb.AppendLine();
        if (db.AccessError is not null)
        {
            sb.AppendLine($"> ⚠️ Metadata could not be read: {Esc(db.AccessError)}");
            await File.WriteAllTextAsync(Path.Combine(dbFolder, "README.md"), sb.ToString());
            return;
        }

        sb.AppendLine($"Owner: {Esc(db.Owner ?? "")} • Size: {db.SizeMb:N2} MB • Recovery: {Esc(db.RecoveryModel ?? "")}");
        if (db.CompatibilityLevel is not null) sb.AppendLine($"Compatibility level: {db.CompatibilityLevel}");
        sb.AppendLine();

        // ERD
        sb.AppendLine("## Entity Relationship Diagram");
        sb.AppendLine();
        sb.AppendLine("```mermaid");
        sb.AppendLine("erDiagram");
        AppendErd(sb, db);
        sb.AppendLine("```");
        sb.AppendLine();

        // Object counts
        sb.AppendLine("## Objects");
        sb.AppendLine();
        sb.AppendLine($"- **Tables:** {db.Tables.Count}");
        sb.AppendLine($"- **Views:** {db.Views.Count}");
        sb.AppendLine($"- **Stored Procedures:** {db.Procedures.Count}");
        sb.AppendLine($"- **Functions:** {db.Functions.Count}");
        sb.AppendLine();

        if (db.Ssrs is not null && db.Ssrs.Reports.Count > 0)
        {
            sb.AppendLine("## SSRS Reports");
            sb.AppendLine();
            sb.AppendLine("| Path | Type | Referenced objects |");
            sb.AppendLine("|---|---|---|");
            foreach (var r in db.Ssrs.Reports)
                sb.AppendLine($"| {Esc(r.Path)} | {Esc(r.ItemType)} | {Esc(string.Join(", ", r.ReferencedObjects))} |");
            sb.AppendLine();
        }

        await File.WriteAllTextAsync(Path.Combine(dbFolder, "README.md"), sb.ToString());
    }

    private static void AppendErd(StringBuilder sb, DatabaseInfo db)
    {
        // Collect all entities (tables + views)
        var entities = db.Tables.Concat(db.Views).ToList();
        if (entities.Count == 0) { sb.AppendLine("    %% No tables or views"); return; }

        // Build FK relationships
        var fks = new List<(string from, string to)>();
        foreach (var t in db.Tables)
            foreach (var fk in t.ForeignKeys)
            {
                var refParts = fk.ReferencedTable.Split('.');
                var refName = refParts.Length == 2 ? $"{refParts[0]}_{refParts[1]}" : refParts[0];
                fks.Add(($"{t.Schema}_{t.Name}", refName));
            }

        // Entity definitions with key columns (quote names containing special chars for Mermaid)
        foreach (var e in entities)
        {
            var entityName = QuoteEntity($"{e.Schema}_{e.Name}");
            sb.AppendLine($"    {entityName} {{");
            foreach (var c in e.Columns.Take(20)) // Limit to 20 cols for readability
            {
                var colType = c.DataType.Replace(" ", "_").Replace("(", "").Replace(")", "").Replace(",", "");
                var markers = "";
                if (c.IsPrimaryKey) markers += " PK";
                sb.AppendLine($"        {colType} {SanitizeAttr(c.Name)}{markers}");
            }
            if (e.Columns.Count > 20) sb.AppendLine($"        %% ... and {e.Columns.Count - 20} more columns");
            sb.AppendLine("    }");
        }

        // Relationships
        foreach (var (from, to) in fks.Distinct())
            sb.AppendLine($"    {QuoteEntity(to)} ||--o{{ {QuoteEntity(from)} : \"references\"");
    }

    private static string QuoteEntity(string name) =>
        name.Any(c => !char.IsLetterOrDigit(c) && c != '_') ? $"\"{name}\"" : name;

    // Mermaid ERD attributes cannot be quoted; sanitize to a bare word instead.
    private static string SanitizeAttr(string name)
    {
        var cleaned = new string(name.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray());
        if (cleaned.Length == 0 || char.IsDigit(cleaned[0])) cleaned = "_" + cleaned;
        return cleaned;
    }

    private static string FormatTable(SchemaObjectInfo t)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {t.FullName}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(t.Description))
        {
            sb.AppendLine($"> {Esc(t.Description)}");
            sb.AppendLine();
        }
        sb.AppendLine($"**Type:** Table");
        sb.AppendLine($"**Rows:** {t.RowCount?.ToString("N0") ?? "N/A"}");
        sb.AppendLine($"**Size:** {t.DataSizeMb?.ToString("N2") ?? "N/A"} MB");
        sb.AppendLine();

        if (t.Columns.Count > 0)
        {
            sb.AppendLine("## Columns");
            sb.AppendLine();
            sb.AppendLine("| # | Column | Type | Nullable | Identity | Computed | PK | Default | Description |");
            sb.AppendLine("|--:|---|---|:--:|:--:|:--:|:--:|---|---|");
            foreach (var c in t.Columns)
                sb.AppendLine($"| {c.Ordinal} | {Esc(c.Name)} | {Esc(c.DataType)} | {(c.IsNullable ? "Y" : "N")} | {(c.IsIdentity ? "Y" : "N")} | {(c.IsComputed ? "Y" : "N")} | {(c.IsPrimaryKey ? "Y" : "N")} | {Esc(c.DefaultDefinition ?? "")} | {Esc(c.Description ?? "")} |");
            sb.AppendLine();
        }

        if (t.Indexes.Count > 0)
        {
            sb.AppendLine("## Indexes");
            sb.AppendLine();
            sb.AppendLine("| Index | Type | PK | Unique | Key columns | Included columns |");
            sb.AppendLine("|---|---|:--:|:--:|---|---|");
            foreach (var i in t.Indexes)
                sb.AppendLine($"| {Esc(i.Name)} | {Esc(i.Type)} | {(i.IsPrimaryKey ? "Y" : "N")} | {(i.IsUnique ? "Y" : "N")} | {Esc(i.KeyColumns)} | {Esc(i.IncludedColumns ?? "")} |");
            sb.AppendLine();
        }

        if (t.ForeignKeys.Count > 0)
        {
            sb.AppendLine("## Foreign Keys");
            sb.AppendLine();
            sb.AppendLine("| FK | Columns | References | Delete | Update |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var fk in t.ForeignKeys)
                sb.AppendLine($"| {Esc(fk.Name)} | {Esc(fk.Columns)} | {Esc(fk.ReferencedTable)}({Esc(fk.ReferencedColumns)}) | {Esc(fk.DeleteAction)} | {Esc(fk.UpdateAction)} |");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string FormatRoutine(RoutineInfo r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {r.FullName}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(r.Description))
        {
            sb.AppendLine($"> {Esc(r.Description)}");
            sb.AppendLine();
        }
        sb.AppendLine($"**Type:** {Esc(r.Type)}");
        sb.AppendLine($"**Created:** {r.Created:yyyy-MM-dd}");
        sb.AppendLine($"**Modified:** {r.Modified:yyyy-MM-dd}");
        sb.AppendLine();

        if (r.Parameters.Count > 0)
        {
            sb.AppendLine("## Parameters");
            sb.AppendLine();
            sb.AppendLine("| Parameter | Type | Output |");
            sb.AppendLine("|---|---|:--:|");
            foreach (var p in r.Parameters)
                sb.AppendLine($"| {Esc(p.Name)} | {Esc(p.DataType)} | {(p.IsOutput ? "Y" : "N")} |");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(r.Definition))
        {
            sb.AppendLine("## Definition");
            sb.AppendLine();
            sb.AppendLine("```sql");
            sb.AppendLine(r.Definition!.Trim());
            sb.AppendLine("```");
        }

        return sb.ToString();
    }

    private async Task AssessRoutine(RoutineInfo r, string folder, DatabaseInfo db)
    {
        if (_aiService is null) return;
        var fileName = $"{SanitizeFileName(r.FullName)}_AI_Assessment.md";
        var filePath = Path.Combine(folder, fileName);
        if (File.Exists(filePath)) return; // Skip if already assessed

        Console.Error.WriteLine($"    AI assessing: {r.FullName}...");
        try
        {
            var prompt = BuildAssessmentPrompt(r, db);
            var assessment = await _aiService.AssessAsync(prompt);
            var sb = new StringBuilder();
            sb.AppendLine($"# AI Assessment: {r.FullName}");
            sb.AppendLine();
            sb.AppendLine($"> Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"> Model: {_aiService.ModelName}");
            sb.AppendLine();
            sb.AppendLine(assessment);
            await File.WriteAllTextAsync(filePath, sb.ToString());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"    ⚠️ AI assessment failed for {r.FullName}: {ex.Message}");
        }
    }

    private static string BuildAssessmentPrompt(RoutineInfo r, DatabaseInfo db)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"You are a SQL Server expert reviewing a stored procedure or function for quality, performance, and maintainability.");
        sb.AppendLine();
        sb.AppendLine($"## Context");
        sb.AppendLine($"- Database: {db.Name}");
        sb.AppendLine($"- Object: {r.FullName} ({r.Type})");
        if (!string.IsNullOrWhiteSpace(r.Description)) sb.AppendLine($"- Description: {r.Description}");
        sb.AppendLine();
        sb.AppendLine($"## Parameters");
        foreach (var p in r.Parameters)
            sb.AppendLine($"- {p.Name} ({p.DataType}){(p.IsOutput ? " OUTPUT" : "")}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(r.Definition))
        {
            sb.AppendLine($"## Definition");
            sb.AppendLine("```sql");
            sb.AppendLine(r.Definition!.Trim());
            sb.AppendLine("```");
        }
        sb.AppendLine();
        sb.AppendLine($"## Task");
        sb.AppendLine($"Provide a concise assessment covering:");
        sb.AppendLine($"1. **Purpose**: What does this routine do?");
        sb.AppendLine($"2. **Quality issues**: Any bugs, anti-patterns, or maintainability concerns?");
        sb.AppendLine($"3. **Performance**: Any indexing, query, or logic inefficiencies?");
        sb.AppendLine($"4. **Security**: SQL injection risks, excessive permissions, etc.?");
        sb.AppendLine($"5. **Recommendations**: Specific improvements suggested.");
        sb.AppendLine();
        sb.AppendLine($"Keep the assessment under 500 words. Be specific and actionable.");
        return sb.ToString();
    }

    private async Task WriteAgentSection(AgentInfo a)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SQL Server Agent Jobs");
        sb.AppendLine();
        sb.AppendLine("| Job | Enabled | Steps | Last run | Status |");
        sb.AppendLine("|---|:--:|--:|---|---|");
        foreach (var j in a.Jobs)
            sb.AppendLine($"| {Esc(j.Name)} | {(j.Enabled ? "Y" : "N")} | {j.Steps.Count} | {j.LastRunTime:yyyy-MM-dd HH:mm} | {Esc(j.LastRunStatus ?? "")} |");
        await File.WriteAllTextAsync(Path.Combine(_rootFolder, "Agent-Jobs.md"), sb.ToString());
    }

    private async Task WriteSsisSection(SsisInfo s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SSIS Packages");
        sb.AppendLine();
        sb.AppendLine("| Package | Storage | Target databases |");
        sb.AppendLine("|---|---|---|");
        foreach (var p in s.Packages)
            sb.AppendLine($"| {Esc(p.QualifiedName)} | {Esc(p.Storage)} | {Esc(string.Join(", ", p.ReferencedDatabases))} |");
        await File.WriteAllTextAsync(Path.Combine(_rootFolder, "SSIS-Packages.md"), sb.ToString());
    }

    private static string SanitizeFileName(string name) =>
        string.Concat(name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));

    private static string Esc(string? s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}