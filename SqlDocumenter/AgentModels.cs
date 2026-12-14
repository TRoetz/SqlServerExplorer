namespace SqlDocumenter;
public sealed class AgentInfo
{
    public List<AgentJobInfo> Jobs { get; } = new();
    public List<string> Notes { get; } = new();
    public IEnumerable<(string Database, string Job, string Step, string Subsystem)> DatabaseUsage =>
        Jobs.SelectMany(j => j.Steps.Where(s => !string.IsNullOrWhiteSpace(s.DatabaseName)).Select(s => (s.DatabaseName!, j.Name, s.StepName, s.Subsystem)));
}
public sealed class AgentJobInfo
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public string? Category { get; set; }
    public string? Owner { get; set; }
    public string? Description { get; set; }
    public DateTime? Created { get; set; }
    public DateTime? LastModified { get; set; }
    public List<AgentStepInfo> Steps { get; } = new();
    public List<AgentScheduleInfo> Schedules { get; } = new();
    public string? LastRunStatus { get; set; }
    public DateTime? LastRunTime { get; set; }
    public int? LastRunDurationSec { get; set; }
    public bool HasSsisStep => Steps.Any(s => s.Subsystem.Equals("SSIS", StringComparison.OrdinalIgnoreCase));
}
public sealed class AgentStepInfo
{
    public int StepId { get; set; }
    public string StepName { get; set; } = "";
    public string Subsystem { get; set; } = "";
    public string? DatabaseName { get; set; }
    public string? Command { get; set; }
    public string? PackageReference { get; set; }
    public string? PackageSource { get; set; }
    public List<string> ReferencedObjects { get; } = new();
}
public sealed class AgentScheduleInfo
{
    public string Name { get; set; } = "";
    public string Frequency { get; set; } = "";
    public bool Enabled { get; set; } = true;
}
