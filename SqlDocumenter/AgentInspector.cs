using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
namespace SqlDocumenter;
public sealed class AgentInspector
{
    public static async Task<bool> IsAvailableAsync(SqlConnection c)
    { await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID('msdb.dbo.sysjobs') IS NOT NULL THEN 1 ELSE 0 END;", c); return Convert.ToInt32(await cmd.ExecuteScalarAsync() ?? 0) == 1; }
    public static async Task<AgentInfo> InspectAsync(SqlConnection c)
    {
        var a = new AgentInfo();
        await Safe(a, "jobs", () => Jobs(c, a));
        await Safe(a, "schedules", () => Schedules(c, a));
        await Safe(a, "history", () => LastRun(c, a));
        return a;
    }
    private static async Task Safe(AgentInfo a, string what, Func<Task> act)
    { try { await act(); } catch (SqlException ex) { a.Notes.Add($"Could not read {what}: {ex.Message.Split('\n')[0]}"); } }
    private static async Task Jobs(SqlConnection c, AgentInfo a)
    {
        const string js = "SELECT j.job_id,j.name,j.enabled,j.description,j.date_created,j.date_modified,SUSER_SNAME(j.owner_sid) AS Owner,c.name AS Category FROM dbo.sysjobs j LEFT JOIN dbo.syscategories c ON c.category_id=j.category_id ORDER BY j.name;";
        var byId = new Dictionary<Guid, AgentJobInfo>();
        await using (var cmd = new SqlCommand(js, c)) await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                var job = new AgentJobInfo { Name = r.GetStringOr("name"), Enabled = r.GetBoolOr("enabled"), Description = r.GetStringOrNull("description"),
                    Created = r.GetDateTimeOrNull("date_created"), LastModified = r.GetDateTimeOrNull("date_modified"), Owner = r.GetStringOrNull("Owner"), Category = r.GetStringOrNull("Category") };
                byId[(Guid)r["job_id"]] = job; a.Jobs.Add(job);
            }
        const string ss = "SELECT s.job_id,s.step_id,s.step_name,s.subsystem,s.database_name,s.command FROM dbo.sysjobsteps s ORDER BY s.job_id,s.step_id;";
        await using (var cmd = new SqlCommand(ss, c)) await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                if (!byId.TryGetValue((Guid)r["job_id"], out var job)) continue;
                var step = new AgentStepInfo { StepId = r.GetInt32Or("step_id"), StepName = r.GetStringOr("step_name"), Subsystem = r.GetStringOr("subsystem"),
                    DatabaseName = r.GetStringOrNull("database_name"), Command = r.GetStringOrNull("command") };
                if (step.Subsystem.Equals("SSIS", StringComparison.OrdinalIgnoreCase)) ParseSsis(step);
                else if (step.Subsystem.Equals("TSQL", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(step.Command))
                    step.ReferencedObjects.AddRange(RdlParser.ExtractObjectsFromSql(step.Command!));
                job.Steps.Add(step);
            }
    }
    private static readonly Regex IsServer = new("/ISSERVER\\s+\"?([^\"\\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FileR = new("/FILE\\s+\"?([^\"]+\\.dtsx)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex SqlR = new("/SQL\\s+\"?([^\"\\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static void ParseSsis(AgentStepInfo s)
    {
        var cmd = s.Command ?? ""; Match m;
        if ((m = IsServer.Match(cmd)).Success) { s.PackageSource = "SSISDB"; s.PackageReference = m.Groups[1].Value; }
        else if ((m = FileR.Match(cmd)).Success) { s.PackageSource = "File System"; s.PackageReference = m.Groups[1].Value; }
        else if ((m = SqlR.Match(cmd)).Success) { s.PackageSource = "MSDB"; s.PackageReference = m.Groups[1].Value; }
    }
    private static async Task Schedules(SqlConnection c, AgentInfo a)
    {
        const string sql = "SELECT j.name AS JobName,s.name AS ScheduleName,s.enabled,s.freq_type,s.freq_interval,s.freq_subday_type,s.freq_subday_interval,s.active_start_time FROM dbo.sysjobs j JOIN dbo.sysjobschedules js ON js.job_id=j.job_id JOIN dbo.sysschedules s ON s.schedule_id=js.schedule_id ORDER BY j.name,s.name;";
        var byName = new Dictionary<string, AgentJobInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in a.Jobs) byName[j.Name] = j;
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            if (!byName.TryGetValue(r.GetStringOr("JobName"), out var job)) continue;
            job.Schedules.Add(new AgentScheduleInfo { Name = r.GetStringOr("ScheduleName"), Enabled = r.GetBoolOr("enabled", true),
                Frequency = Desc(r.GetInt32Or("freq_type"), r.GetInt32Or("freq_interval"), r.GetInt32Or("freq_subday_type"), r.GetInt32Or("freq_subday_interval"), r.GetInt32Or("active_start_time")) });
        }
    }
    private static async Task LastRun(SqlConnection c, AgentInfo a)
    {
        const string sql = "WITH h AS (SELECT job_id,run_status,run_date,run_time,run_duration,ROW_NUMBER() OVER (PARTITION BY job_id ORDER BY run_date DESC,run_time DESC) AS rn FROM dbo.sysjobhistory WHERE step_id=0) SELECT j.name AS JobName,h.run_status,h.run_date,h.run_time,h.run_duration FROM h JOIN dbo.sysjobs j ON j.job_id=h.job_id WHERE h.rn=1;";
        var byName = new Dictionary<string, AgentJobInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in a.Jobs) byName[j.Name] = j;
        await using var cmd = new SqlCommand(sql, c); await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            if (!byName.TryGetValue(r.GetStringOr("JobName"), out var job)) continue;
            job.LastRunStatus = r.GetInt32Or("run_status") switch { 0 => "Failed", 1 => "Succeeded", 2 => "Retry", 3 => "Canceled", 4 => "In Progress", _ => "Unknown" };
            job.LastRunTime = Dt(r.GetInt32Or("run_date"), r.GetInt32Or("run_time"));
            job.LastRunDurationSec = Dur(r.GetInt32Or("run_duration"));
        }
    }
    private static DateTime? Dt(int d, int t)
    { if (d <= 0) return null; try { return new DateTime(d / 10000, d / 100 % 100, d % 100, t / 10000, t / 100 % 100, t % 100); } catch { return null; } }
    private static int Dur(int d) => d / 10000 * 3600 + d / 100 % 100 * 60 + d % 100;
    private static string Desc(int ft, int fi, int st, int si, int start)
    {
        string at = $"{start / 10000:D2}:{start / 100 % 100:D2}";
        return ft switch { 1 => $"Once at {at}", 4 => st is 2 or 4 or 8 ? $"Daily every {si} {(st == 2 ? "sec" : st == 4 ? "min" : "hr")}" : $"Daily at {at}",
            8 => $"Weekly at {at}", 16 => $"Monthly at {at}", 32 => $"Monthly relative at {at}", 64 => "When SQL Agent starts", 128 => "When CPU idle", _ => $"At {at}" };
    }
}
