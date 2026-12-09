using System.Globalization;
using System.Text.Json;

namespace AdsAutomationLauncher.Services;

public sealed record ResourceSample(DateTimeOffset Time, string ServerKey, string ServerName,
    string ServiceKey, string ServiceName, double? Cpu, double? Gpu, string Status, string SessionId = "");

/// <summary>只管理专用目录中的 resource-yyyyMMdd.jsonl；按滚动一个月保留，时间使用 UTC。</summary>
public sealed class ResourceHistoryStore
{
    public string RootDirectory { get; }
    private readonly Func<DateTimeOffset> _clock;
    public ResourceHistoryStore(string? root = null, Func<DateTimeOffset>? clock = null)
    {
        RootDirectory = Path.GetFullPath(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdsAutomationLauncher", "ResourceHistory"));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    private void CheckPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full != RootDirectory && !full.StartsWith(RootDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("监控数据路径越界。");
        if ((File.Exists(full) || Directory.Exists(full)) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("监控数据路径不允许符号链接或联接点。");
        for (var info = new DirectoryInfo(full).Parent; info != null; info = info.Parent)
            if ((File.Exists(info.FullName) || Directory.Exists(info.FullName)) && (File.GetAttributes(info.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("监控数据目录不允许符号链接或联接点。");
    }

    private FileStream Acquire()
    {
        CheckPath(RootDirectory);
        Directory.CreateDirectory(RootDirectory);
        var path = Path.Combine(RootDirectory, "history.lock");
        CheckPath(path);
        // 多实例串行访问；繁忙时本轮跳过，避免阻塞界面或破坏半写入的数据。
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private IEnumerable<(string Path, DateTime Date)> Files()
    {
        foreach (var path in Directory.EnumerateFiles(RootDirectory, "resource-*.jsonl"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 17 || !DateTime.TryParseExact(name[9..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            CheckPath(path);
            yield return (path, date);
        }
    }

    private static IEnumerable<ResourceSample> ReadFile(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            ResourceSample? sample;
            try { sample = JsonSerializer.Deserialize<ResourceSample>(line); }
            catch (JsonException) { throw new IOException("监控历史文件损坏：" + Path.GetFileName(path)); }
            if (sample == null) throw new IOException("监控历史记录为空。");
            yield return sample;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        var cutoff = now.ToUniversalTime().AddMonths(-1);
        // 持有锁时不存在活跃写入；中断替换留下的副本可移除，原始 jsonl 仍完整保留。
        foreach (var pending in Directory.EnumerateFiles(RootDirectory, "resource-*.jsonl.pending"))
        {
            var name = Path.GetFileName(pending);
            if (name.Length != 31 || !DateTime.TryParseExact(name.Substring(9, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            CheckPath(pending);
            File.Delete(pending);
        }
        foreach (var file in Files().ToList())
        {
            if (file.Date < cutoff.UtcDateTime.Date) File.Delete(file.Path);
            else if (file.Date == cutoff.UtcDateTime.Date)
            {
                var records = ReadFile(file.Path).ToList();
                var kept = records.Where(sample => sample.Time >= cutoff).ToList();
                if (kept.Count == records.Count) continue;
                var pending = file.Path + ".pending";
                CheckPath(pending);
                File.WriteAllLines(pending, kept.Select(sample => JsonSerializer.Serialize(sample)));
                File.Move(pending, file.Path, overwrite: true);
            }
        }
    }

    public void Append(IReadOnlyList<ResourceSample> samples)
    {
        using var access = Acquire();
        var now = _clock().ToUniversalTime();
        Prune(now);
        foreach (var group in samples.Where(sample => sample.Time >= now.AddMonths(-1) && sample.Time <= now).GroupBy(sample => sample.Time.UtcDateTime.Date))
        {
            var path = Path.Combine(RootDirectory, "resource-" + group.Key.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
            CheckPath(path);
            File.AppendAllLines(path, group.Select(sample => JsonSerializer.Serialize(sample)));
        }
    }

    public List<ResourceSample> Read(DateTimeOffset since, CancellationToken cancellation = default)
    {
        using var access = Acquire();
        var now = _clock().ToUniversalTime();
        Prune(now);
        var cutoff = since > now.AddMonths(-1) ? since : now.AddMonths(-1);
        var result = new List<ResourceSample>();
        foreach (var file in Files().Where(file => file.Date >= cutoff.UtcDateTime.Date && file.Date <= now.UtcDateTime.Date))
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var sample in ReadFile(file.Path))
            {
                cancellation.ThrowIfCancellationRequested();
                if (sample.Time >= cutoff && sample.Time <= now) result.Add(sample);
            }
        }
        return result.OrderBy(sample => sample.Time).ToList();
    }
}
