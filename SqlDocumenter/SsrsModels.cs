namespace SqlDocumenter;
public sealed class SsrsCatalogInfo
{
    public int FolderCount { get; set; }
    public List<SsrsItemInfo> Reports { get; } = new();
    public List<SsrsItemInfo> Datasets { get; } = new();
    public List<SsrsDataSourceInfo> DataSources { get; } = new();
    public List<SsrsSubscriptionInfo> Subscriptions { get; } = new();
    public List<SsrsExecutionStat> RecentExecutions { get; } = new();
    public List<string> Notes { get; } = new();
}
public sealed class SsrsItemInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string ItemType { get; set; } = "";
    public bool Hidden { get; set; }
    public string? Description { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? CreationDate { get; set; }
    public string? ModifiedBy { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public List<SsrsDatasetQuery> Datasets { get; } = new();
    public string? RdlParseNote { get; set; }
    public IEnumerable<string> ReferencedObjects =>
        Datasets.SelectMany(d => d.ReferencedObjects).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
}
public sealed class SsrsDatasetQuery
{
    public string DatasetName { get; set; } = "";
    public string? DataSourceName { get; set; }
    public string CommandType { get; set; } = "Text";
    public string? CommandText { get; set; }
    public List<string> Fields { get; } = new();
    public List<string> ReferencedObjects { get; } = new();
}
public sealed class SsrsDataSourceInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Provider { get; set; }
    public string? CredentialRetrieval { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTime? ModifiedDate { get; set; }
}
public sealed class SsrsSubscriptionInfo
{
    public string ReportPath { get; set; } = "";
    public string? Owner { get; set; }
    public string? Description { get; set; }
    public string? DeliveryExtension { get; set; }
    public string? EventType { get; set; }
    public string? LastStatus { get; set; }
    public DateTime? LastRunTime { get; set; }
}
public sealed class SsrsExecutionStat
{
    public string ItemPath { get; set; } = "";
    public int Executions { get; set; }
    public long AvgMs { get; set; }
    public DateTime? LastRun { get; set; }
}
