namespace SqlDocumenter;
public sealed class SsisInfo
{
    public bool HasSsisDb { get; set; }
    public bool HasMsdbPackages { get; set; }
    public List<SsisPackageInfo> Packages { get; } = new();
    public List<SsisExecutionInfo> RecentExecutions { get; } = new();
    public List<string> Notes { get; } = new();
    public IEnumerable<(string Database, string Package)> DatabaseUsage =>
        Packages.SelectMany(p => p.ReferencedDatabases.Select(db => (db, p.QualifiedName))).Distinct();
}
public sealed class SsisPackageInfo
{
    public string Storage { get; set; } = "";
    public string? Folder { get; set; }
    public string? Project { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Owner { get; set; }
    public DateTime? Created { get; set; }
    public DateTime? LastDeployed { get; set; }
    public List<SsisConnectionInfo> Connections { get; } = new();
    public string? ParseNote { get; set; }
    // [v3] runtime component inventory + Task Factory rollups
    public List<SsisComponentInfo> Components { get; } = new();
    public bool UsesTaskFactory => Components.Any(c => c.IsTaskFactory);
    public IEnumerable<string> ThirdPartyPublishers =>
        Components.Where(c => c.IsThirdParty).Select(c => c.Publisher!)
                  .Distinct(StringComparer.OrdinalIgnoreCase);
    public string QualifiedName => Storage == "SSISDB" ? $"\\{Folder}\\{Project}\\{Name}" : $"[MSDB]\\{Folder}\\{Name}";
    public IEnumerable<string> ReferencedDatabases =>
        Connections.Where(c => !string.IsNullOrWhiteSpace(c.Database)).Select(c => c.Database!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
}
public sealed class SsisConnectionInfo
{
    public string Name { get; set; } = "";
    public string? Server { get; set; }
    public string? Database { get; set; }
    public string? Provider { get; set; }
    public string? Raw { get; set; }
}
// [v3] a discovered runtime component (data-flow component or control-flow task).
public sealed class SsisComponentInfo
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";          // DataFlowComponent / ControlFlowTask
    public string TypeName { get; set; } = "";       // componentClassID / UserComponentTypeName / ExecutableType
    public string? Publisher { get; set; }           // Task Factory / CozyRoc / Microsoft (native) / Third-party
    public bool IsThirdParty { get; set; }
    public bool IsTaskFactory { get; set; }
}
public sealed class SsisExecutionInfo
{
    public string FolderName { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string PackageName { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? StartTime { get; set; }
    public int? DurationSec { get; set; }
    public string? ExecutedAs { get; set; }
}
