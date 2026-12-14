namespace SqlDocumenter;
public sealed class ServerInfo
{
    public string ServerName { get; set; } = "";
    public string ProductVersion { get; set; } = "";
    public string ProductLevel { get; set; } = "";
    public string Edition { get; set; } = "";
    public string Collation { get; set; } = "";
    public string? HostName { get; set; }     // machine hosting the instance (MachineName)
    public string? IpAddress { get; set; }     // local_net_address of the connection
    public List<DatabaseInfo> Databases { get; } = new();
    public AgentInfo? Agent { get; set; }
    public SsisInfo? Ssis { get; set; }
}
public sealed class DatabaseInfo
{
    public string Name { get; set; } = "";
    public string? Owner { get; set; }
    public DateTime? CreateDate { get; set; }
    public string? Collation { get; set; }
    public string? State { get; set; }
    public string? RecoveryModel { get; set; }
    public string? CompatibilityLevel { get; set; }
    public decimal SizeMb { get; set; }
    public List<SchemaObjectInfo> Tables { get; } = new();
    public List<SchemaObjectInfo> Views { get; } = new();
    public List<RoutineInfo> Procedures { get; } = new();
    public List<RoutineInfo> Functions { get; } = new();
    public SsrsCatalogInfo? Ssrs { get; set; }
    public string? AccessError { get; set; }
}
public sealed class SchemaObjectInfo
{
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public long? RowCount { get; set; }
    public decimal? DataSizeMb { get; set; }
    public List<ColumnInfo> Columns { get; } = new();
    public List<IndexInfo> Indexes { get; } = new();
    public List<ForeignKeyInfo> ForeignKeys { get; } = new();
    public string FullName => $"{Schema}.{Name}";
}
public sealed class ColumnInfo
{
    public int Ordinal { get; set; }
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "";
    public bool IsNullable { get; set; }
    public bool IsIdentity { get; set; }
    public bool IsComputed { get; set; }
    public bool IsPrimaryKey { get; set; }
    public string? DefaultDefinition { get; set; }
    public string? Description { get; set; }
}
public sealed class IndexInfo
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool IsPrimaryKey { get; set; }
    public bool IsUnique { get; set; }
    public string KeyColumns { get; set; } = "";
    public string? IncludedColumns { get; set; }
}
public sealed class ForeignKeyInfo
{
    public string Name { get; set; } = "";
    public string Columns { get; set; } = "";
    public string ReferencedTable { get; set; } = "";
    public string ReferencedColumns { get; set; } = "";
    public string DeleteAction { get; set; } = "";
    public string UpdateAction { get; set; } = "";
}
public sealed class RoutineInfo
{
    public string Schema { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime? Created { get; set; }
    public DateTime? Modified { get; set; }
    public string? Description { get; set; }
    public string? Definition { get; set; }
    public List<ParameterInfo> Parameters { get; } = new();
    public string FullName => $"{Schema}.{Name}";
}
public sealed class ParameterInfo
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "";
    public bool IsOutput { get; set; }
}
