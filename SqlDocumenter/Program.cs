using Microsoft.Data.SqlClient;
using SqlDocumenter;
using Microsoft.Extensions.Configuration;
var opts = ParseArgs(args);
if (opts is null) return 1;
bool storeOnly = opts.GraphPath is not null || opts.ExportJsonPath is not null
                 || opts.ImportEaPath is not null || opts.BuildGraphOnly;
if (storeOnly)
{
    if (string.IsNullOrWhiteSpace(opts.SqlitePath)) { Console.Error.WriteLine("ERROR: these modes require --sqlite <store.db>."); return 1; }
    try
    {
        if (opts.ImportEaPath is not null || opts.BuildGraphOnly)
        {
            using var store = new LineageStore(opts.SqlitePath!);
            if (opts.ImportEaPath is not null)
                Console.Error.WriteLine($"Imported {store.ImportEa(opts.ImportEaPath!)} EA entities from {opts.ImportEaPath}.");
            store.BuildGraph();
            var s = store.Summary();
            Console.Error.WriteLine($"Knowledge graph rebuilt: {s.nodes} node(s), {s.edges} edge(s).");
        }
        if (opts.GraphPath is not null)
        {
            var fmt = (opts.GraphFormat ?? "mermaid").ToLowerInvariant() switch
            { "dot" or "graphviz" => GraphFormat.Dot, "graphml" or "gephi" => GraphFormat.Graphml, _ => GraphFormat.Mermaid };
            using var ex = new GraphExporter(opts.SqlitePath!);
            var (nn, ee, xs) = ex.Stats();
            await File.WriteAllTextAsync(opts.GraphPath!, ex.Export(fmt));
            Console.Error.WriteLine($"Estate graph ({fmt}) written: {Path.GetFullPath(opts.GraphPath!)} — {nn} nodes, {ee} edges, {xs} cross-server.");
        }
        if (opts.ExportJsonPath is not null)
        {
            using var dash = new DashboardExporter(opts.SqlitePath!);
            await File.WriteAllTextAsync(opts.ExportJsonPath!, dash.BuildJson());
            Console.Error.WriteLine($"Dashboard JSON written: {Path.GetFullPath(opts.ExportJsonPath!)}");
        }
        return 0;
    }
    catch (Exception ex) { Console.Error.WriteLine($"EXPORT ERROR: {ex.Message}"); return 4; }
}
var b = new SqlConnectionStringBuilder();
if (!string.IsNullOrWhiteSpace(opts.Connection)) b.ConnectionString = opts.Connection;
else
{
    if (string.IsNullOrWhiteSpace(opts.Server)) { Console.Error.WriteLine("ERROR: --server or --connection required."); return 1; }
    b.DataSource = opts.Server;
    if (!string.IsNullOrEmpty(opts.User)) { b.UserID = opts.User; b.Password = opts.Password ?? ""; }
    else b.IntegratedSecurity = true;
    b.TrustServerCertificate = opts.TrustCert; b.Encrypt = true;
}
b.ConnectTimeout = 30; b.ApplicationName = "sqldoc";
Console.Error.WriteLine($"Connecting to {b.DataSource} ...");
try
{
    var inspector = new SqlInspector(b.ConnectionString, opts.IncludeSystem, ssrs: !opts.NoSsrs, agent: !opts.NoAgent, ssis: !opts.NoSsis);
    var filter = opts.Databases?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var server = await inspector.InspectAsync(filter);
    Console.Error.WriteLine($"Documented {server.Databases.Count} database(s) on host {server.HostName} [{server.IpAddress}].");
    await File.WriteAllTextAsync(opts.Output, new MarkdownWriter(opts.FullDoc).Build(server));
    Console.Error.WriteLine($"Written: {Path.GetFullPath(opts.Output)}");

    // Folder-per-database documentation with optional AI assessment
    if (!string.IsNullOrWhiteSpace(opts.DocFolder))
    {
        AiAssessmentService? aiService = null;
        if (opts.AssessAi)
        {
            try
            {
                var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true)
                    .Build();
                aiService = new AiAssessmentService(config);
                Console.Error.WriteLine($"  AI assessment enabled: {aiService.ModelName} at configured endpoint");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  ⚠️ AI assessment disabled: {ex.Message}");
            }
        }
        var folderWriter = new DocFolderWriter(opts.DocFolder, aiService);
        await folderWriter.WriteAsync(server);
        Console.Error.WriteLine($"  Folder documentation written to: {Path.GetFullPath(opts.DocFolder)}");
    }
    if (!string.IsNullOrWhiteSpace(opts.SqlitePath))
    {
        Console.Error.WriteLine($"Persisting environment to {opts.SqlitePath} ...");
        using var store = new LineageStore(opts.SqlitePath!);
        store.Save(server);
        store.ResolveReferences();
        if (opts.ImportEaPath is not null)
            Console.Error.WriteLine($"Imported {store.ImportEa(opts.ImportEaPath!)} EA entities.");
        store.BuildGraph();
        var s = store.Summary();
        Console.Error.WriteLine($"  Store: {s.servers} server(s), {s.databases} db, {s.objects} objects, {s.columns} columns, {s.refs} refs, {s.crossDb} cross-db, graph {s.nodes} nodes/{s.edges} edges.");
    }
    return 0;
}
catch (SqlException ex) { Console.Error.WriteLine($"SQL ERROR: {ex.Message}"); return 2; }
catch (Exception ex) { Console.Error.WriteLine($"ERROR: {ex.Message}"); return 3; }
static Options? ParseArgs(string[] args)
{
    if (args.Contains("--help") || args.Contains("-h"))
    {
        Console.WriteLine("sqldoc - SQL Server -> Markdown + SQLite environment + EA knowledge graph.\n" +
            "  sqldoc --server <host> --output dict.md --sqlite estate.db [--import-ea ea.json] [--trust-cert]\n" +
            "  sqldoc --server <host> --doc-folder ./docs [--assess-ai]    (folder-per-database docs)\n" +
            "  sqldoc --sqlite estate.db --import-ea ea.json    (import EA + rebuild graph)\n" +
            "  sqldoc --sqlite estate.db --build-graph          (rebuild graph)\n" +
            "  sqldoc --sqlite estate.db --graph estate.mmd [--graph-format mermaid|dot|graphml]\n" +
            "  sqldoc --sqlite estate.db --export-json dashboard.json");
        return null;
    }
    var o = new Options();
    for (int i = 0; i < args.Length; i++)
        switch (args[i])
        {
            case "--server": o.Server = Next(args, ref i); break;
            case "--connection": o.Connection = Next(args, ref i); break;
            case "--databases": o.Databases = Next(args, ref i); break;
            case "--user": o.User = Next(args, ref i); break;
            case "--password": o.Password = Next(args, ref i); break;
            case "--output": o.Output = Next(args, ref i) ?? o.Output; break;
            case "--sqlite": o.SqlitePath = Next(args, ref i); break;
            case "--import-ea": o.ImportEaPath = Next(args, ref i); break;
            case "--build-graph": o.BuildGraphOnly = true; break;
            case "--graph": o.GraphPath = Next(args, ref i); break;
            case "--graph-format": o.GraphFormat = Next(args, ref i); break;
            case "--export-json": o.ExportJsonPath = Next(args, ref i); break;
            case "--include-system": o.IncludeSystem = true; break;
            case "--no-ssrs": o.NoSsrs = true; break;
            case "--no-agent": o.NoAgent = true; break;
            case "--no-ssis": o.NoSsis = true; break;
            case "--trust-cert": o.TrustCert = true; break;
            case "--full-doc": o.FullDoc = true; break;
            case "--doc-folder": o.DocFolder = Next(args, ref i); break;
            case "--assess-ai": o.AssessAi = true; break;
            default: Console.Error.WriteLine($"Unknown argument: {args[i]}"); break;
        }
    return o;
    static string? Next(string[] a, ref int i) => (i + 1 < a.Length) ? a[++i] : null;
}
sealed class Options
{
    public string? Server, Connection, Databases, User, Password, SqlitePath, GraphPath, GraphFormat, ExportJsonPath, ImportEaPath, DocFolder;
    public string Output = "sql-dictionary.md";
    public bool BuildGraphOnly, IncludeSystem, NoSsrs, NoAgent, NoSsis, TrustCert, FullDoc, AssessAi;
}
