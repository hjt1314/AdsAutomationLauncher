using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Services;

namespace AdsLauncher.LocalAgent;

internal sealed record ManualSqlFile(string Name, string Sha256, int Bytes, string ContentBase64);
internal sealed record ManualSqlSource(string Kind, string Repository, string Branch, string CommitSha);
internal sealed class ManualSqlPlan
{
    public int Version { get; set; }
    public string Id { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string ServiceId { get; set; } = "";
    public string Revision { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public ManualSqlSource Source { get; set; } = new("upload", "", "", "");
    public List<ManualSqlFile> Files { get; set; } = new();

    internal static void ValidateArguments(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Count() != 2 ||
            args.EnumerateObject().Any(p => p.Name is not ("planId" or "planHash") || p.Value.ValueKind != JsonValueKind.String) ||
            !Guid.TryParseExact(args.GetProperty("planId").GetString(), "D", out _) || !Regex.IsMatch(args.GetProperty("planHash").GetString() ?? "", "^[a-f0-9]{64}$"))
            throw new InvalidDataException("SQL 请求身份无效。");
    }

    internal void Validate(AgentJob job, JsonElement raw)
    {
        ValidateArguments(job.Arguments);
        if (Version != 1 || Id != job.Arguments.GetProperty("planId").GetString() || ServiceId != job.ServiceId || Revision != job.ConfigurationRevision ||
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw.GetRawText()))).ToLowerInvariant() != job.Arguments.GetProperty("planHash").GetString() ||
            string.IsNullOrWhiteSpace(GroupId) || GroupId == "all" || Files.Count is < 1 or > 20 || Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Files.Count ||
            Source.Kind is not ("upload" or "git") || Source.Kind == "git" && (Source.Branch != "main" || !Regex.IsMatch(Source.CommitSha, "^[a-f0-9]{40}$")))
            throw new InvalidDataException("SQL 内容、环境或配置身份不一致。");
        long total = 0;
        foreach (var file in Files)
        {
            if (!RemotePublishManager.IsSafeRelativePath(file.Name) || file.Name.Contains('\\') || !file.Name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                file.Bytes is < 1 or > 1024 * 1024 || !Regex.IsMatch(file.Sha256, "^[a-f0-9]{64}$")) throw new InvalidDataException("SQL 文件清单无效。");
            var bytes = Convert.FromBase64String(file.ContentBase64); total += bytes.Length;
            if (bytes.Length != file.Bytes || total > 4 * 1024 * 1024 || Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != file.Sha256)
                throw new InvalidDataException("SQL 字节或哈希发生变化。");
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (string.IsNullOrWhiteSpace(text.TrimStart('\uFEFF')) || text.Contains('\0')) throw new InvalidDataException("SQL 不是有效的 UTF-8 文件。");
        }
    }
}

internal sealed record ManualSqlTarget(string Server, string Database, string BackupDirectory);
internal sealed record ManualSqlFileResult(string Name, string State, string Message);
internal sealed class ManualSqlResult
{
    public int Version { get; set; } = 1;
    public string PlanId { get; set; } = "";
    public string State { get; set; } = "preparing";
    public string Message { get; set; } = "正在核对 SQL 任务。";
    public ManualSqlTarget? Target { get; set; }
    public List<ManualSqlFileResult> Files { get; set; } = new();
}
internal sealed class ManualSqlState
{
    public string PlanHash { get; set; } = "";
    public string EnvironmentHash { get; set; } = "";
    public string SqlConfigurationHash { get; set; } = "";
    public string Phase { get; set; } = "preflight";
    public string ExecutionPolicy { get; set; } = "";
    // 保留预检凭据以及历史备份票据，旧 Pending 只能查询原请求。
    public PreparedDatabaseUpgrade? BackupTicket { get; set; }
    public RemoteSqlExecutionTicket? SqlTicket { get; set; }
    public ManualSqlResult Result { get; set; } = new();
}
