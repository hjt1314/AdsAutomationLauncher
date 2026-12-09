using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

public sealed record GitHubRunRecord(string Id, string ServiceId, string ServiceName, GitHubPublishSettings Binding,
    DateTimeOffset SentAt, string State, long? RunId = null, string Conclusion = "", string HeadSha = "")
{
    public bool Pending => State is not ("completed" or "rejected" or "acknowledged");
    public override string ToString() => $"{SentAt.LocalDateTime:MM-dd HH:mm:ss} · {ServiceName} · {Binding.Branch} · {State} · {Conclusion}";
}

public sealed class GitHubRunStore
{
    private readonly GitHubLocalFiles _files;
    public GitHubRunStore(string? root = null) { _files = new(root); }
    public List<GitHubRunRecord> Load() => _files.Read<List<GitHubRunRecord>>("runs.json") ?? new();
    public bool HasPending(string? serviceId = null) => Load().Any(r => r.Pending && (serviceId == null || r.ServiceId == serviceId));
    public List<GitHubRunRecord> History(string? serviceId = null, GitHubPublishSettings? binding = null) => Load()
        .Where(r => serviceId == null || r.ServiceId == serviceId || binding != null && SameTarget(r.Binding, binding))
        .OrderByDescending(r => r.SentAt).ToList();
    public static bool SameTarget(GitHubPublishSettings a, GitHubPublishSettings b) => a.Repository.Equals(b.Repository, StringComparison.OrdinalIgnoreCase) &&
        a.Branch == b.Branch && a.Workflow == b.Workflow && a.ProjectPath == b.ProjectPath;
    public GitHubRunRecord Begin(string serviceId, string serviceName, GitHubPublishSettings binding)
    {
        binding.Validate();
        using var access = _files.Lock();
        var all = _files.ReadUnlocked<List<GitHubRunRecord>>("runs.json") ?? new();
        if (all.Any(r => r.Pending && (r.ServiceId == serviceId || SameTarget(r.Binding, binding))))
            throw new InvalidOperationException("该服务或相同发布目标仍有未完成/待确认任务，请先查询原任务。");
        var record = new GitHubRunRecord(Guid.NewGuid().ToString("N"), serviceId, serviceName, binding.Copy(), DateTimeOffset.UtcNow, "sending");
        all.Add(record); _files.WriteUnlocked("runs.json", all); return record;
    }
    public void Update(GitHubRunRecord record)
    {
        using var access = _files.Lock();
        var all = _files.ReadUnlocked<List<GitHubRunRecord>>("runs.json") ?? new();
        var index = all.FindIndex(r => r.Id == record.Id);
        if (index < 0) throw new IOException("原 GitHub 任务记录不存在。");
        all[index] = record; _files.WriteUnlocked("runs.json", all);
    }
    public GitHubRunRecord Claim(GitHubRunRecord record)
    {
        using var access = _files.Lock();
        var all = _files.ReadUnlocked<List<GitHubRunRecord>>("runs.json") ?? new();
        var index = all.FindIndex(r => r.Id == record.Id);
        if (index < 0 || all[index].State != "sending") throw new InvalidOperationException("发布请求已提交或待核查，不能重复发送。");
        all[index] = all[index] with { State = "dispatching" };
        _files.WriteUnlocked("runs.json", all);
        return all[index];
    }
}
