using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>启动器存活期间每分钟一轮；同连接只读查询一次，不接受新主机指纹。</summary>
public sealed class RemoteResourceMonitor : IDisposable
{
    internal sealed record CpuProcess(int ProcessId, string CreatedUtc, string Name, string CommandLine, string ExecutablePath, double CpuTicks);
    internal sealed record GpuEngine(int ProcessId, string Engine, double Percent);
    internal sealed record Snapshot(DateTimeOffset Time, int Cores, CpuProcess[] Processes, double? TotalCpu, GpuEngine[] Engines, bool GpuAvailable);
    private readonly Dictionary<string, Snapshot> _previous = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private int _busy;
    private DateTimeOffset _next;
    public ResourceHistoryStore Store { get; } = new();
    public string LastStatus { get; private set; } = "等待首次采样";
    public event Action? Updated;

    internal static string ServerKey(RemotePublishSettings p) => Hash(p.Host.Trim().ToLowerInvariant() + "|" + p.Port + "|" + p.Username + "|" + p.HostKeyFingerprint);
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string ServiceKey(ServiceConfig service) => service.Id + "-" + Hash(service.Publish.RemoteDirectory.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant() + "|" + service.Publish.DllPath.ToUpperInvariant());
    private static string ConnectionKey(ServiceConfig service) => ServerKey(service.Publish) + "-" + RemoteRuntimeMonitor.ConfigurationKey(new RemotePublishSettings
    {
        Host = service.Publish.Host, Port = service.Publish.Port, Username = service.Publish.Username,
        Authentication = service.Publish.Authentication, ProtectedSecret = service.Publish.ProtectedSecret,
        PrivateKeyPath = service.Publish.PrivateKeyPath, HostKeyFingerprint = service.Publish.HostKeyFingerprint
    });

    public async Task TickAsync(IReadOnlyList<ServiceConfig> services)
    {
        if (_stop.IsCancellationRequested || DateTimeOffset.UtcNow < _next || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        try
        {
            // 在 UI 线程拍快照；快照异常也必须进入 finally 释放忙碌状态。
            var copied = services.Select(s => new ServiceConfig { Id = s.Id, Name = s.Name, Publish = s.Publish.Copy() }).ToArray();
            await Task.Run(() => Collect(copied), _stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { LastStatus = "采样或历史存储失败，请检查服务配置及监控目录权限；下轮重试。"; }
        finally
        {
            _next = DateTimeOffset.UtcNow.AddMinutes(1);
            Interlocked.Exchange(ref _busy, 0);
            if (!_stop.IsCancellationRequested) Updated?.Invoke();
        }
    }

    private void Collect(ServiceConfig[] services)
    {
        var samples = new List<ResourceSample>();
        var activeKeys = new HashSet<string>();
        foreach (var group in services.GroupBy(ConnectionKey))
        {
            _stop.Token.ThrowIfCancellationRequested();
            activeKeys.Add(group.Key);
            var settings = group.First().Publish;
            var server = ServerKey(settings);
            var serverName = string.IsNullOrWhiteSpace(settings.Host) ? "未配置服务器" : settings.Host + ":" + settings.Port + " · " + settings.Username;
            ResourceSample Missing(ServiceConfig service, string status) => new(DateTimeOffset.UtcNow, server, serverName, ServiceKey(service), service.Name, null, null, status);
            if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.HostKeyFingerprint))
            {
                samples.AddRange(group.Select(s => Missing(s, "未配置服务器或未确认主机指纹")));
                _previous.Remove(group.Key);
                continue;
            }
            Snapshot snapshot;
            try { snapshot = Query(settings, _stop.Token); }
            catch (Exception) when (!_stop.IsCancellationRequested)
            {
                // 不保存异常原文，防止命令、连接或认证信息进入历史。
                samples.AddRange(group.Select(s => Missing(s, "连接或采样失败（无数据）")));
                samples.Add(new(DateTimeOffset.UtcNow, server, serverName, "total", "服务器总占用", null, null, "连接或采样失败（无数据）"));
                _previous.Remove(group.Key);
                continue;
            }
            _previous.TryGetValue(group.Key, out var before);
            var collectedAt = DateTimeOffset.UtcNow;
            var processes = snapshot.Processes.Select(p => new RemoteProcessInfo
            {
                ProcessId = p.ProcessId, CreatedUtc = p.CreatedUtc, Name = p.Name, CommandLine = p.CommandLine, ExecutablePath = p.ExecutablePath
            }).ToArray();
            samples.Add(new(collectedAt, server, serverName, "total", "服务器总占用", Valid(snapshot.TotalCpu), Gpu(snapshot, null), snapshot.GpuAvailable ? "正常" : "GPU 不支持或无可用计数器"));
            foreach (var service in group)
            {
                if (service.Publish.Kind == PublishKind.StaticFiles)
                {
                    samples.Add(Missing(service, "静态文件无独立服务进程"));
                    continue;
                }
                try
                {
                    var p = RemotePublishManager.ResolveSettings(service);
                    if (!Path.IsPathFullyQualified(p.RemoteDirectory) || !RemotePublishManager.IsSafeRelativePath(p.DllPath))
                    { samples.Add(Missing(service, "发布目录或 DLL 配置不完整")); continue; }
                    var status = RemoteRuntimeMonitor.Match(p, processes, out var matches);
                    var knownStopped = status.Text == "未运行";
                    var ids = matches.Select(m => m.ProcessId).ToHashSet();
                    var cpu = ids.Count > 0 ? Cpu(snapshot, before, ids) : knownStopped ? 0d : (double?)null;
                    var gpu = ids.Count > 0 || knownStopped ? Gpu(snapshot, ids) : null;
                    var detail = status.Text + (cpu == null && ids.Count > 0 ? "；CPU 建立基线或采样中断" : "")
                        + (!snapshot.GpuAvailable ? "；GPU 不支持或无可用计数器" : "");
                    samples.Add(new(collectedAt, server, serverName, ServiceKey(service), service.Name, cpu, gpu, detail));
                }
                catch (Exception) { samples.Add(Missing(service, "无法可靠识别服务进程")); }
            }
            _previous[group.Key] = snapshot;
        }
        foreach (var key in _previous.Keys.Where(k => !activeKeys.Contains(k)).ToList()) _previous.Remove(key);
        _stop.Token.ThrowIfCancellationRequested();
        Store.Append(samples.Select(sample => sample with { SessionId = _sessionId }).ToArray()); // 无服务时也执行过期清理。
        LastStatus = $"最近采样：{DateTime.Now:HH:mm:ss}；{samples.Count} 条记录。关闭启动器期间不采集。";
    }

    private static double? Valid(double? value) => value.HasValue && double.IsFinite(value.Value) && value >= 0 ? Math.Clamp(value.Value, 0, 100) : null;
    internal static double? Cpu(Snapshot current, Snapshot? before, HashSet<int> ids)
    {
        if (before == null || current.Cores <= 0 || current.Cores != before.Cores) return null;
        var elapsed = (current.Time - before.Time).TotalSeconds;
        if (elapsed <= 0 || elapsed > 150) return null;
        double ticks = 0;
        foreach (var id in ids)
        {
            var now = current.Processes.FirstOrDefault(p => p.ProcessId == id);
            var old = before.Processes.FirstOrDefault(p => p.ProcessId == id);
            if (now == null || old == null || string.IsNullOrWhiteSpace(now.CreatedUtc) || now.CreatedUtc != old.CreatedUtc || now.CpuTicks < old.CpuTicks) return null;
            ticks += now.CpuTicks - old.CpuTicks;
        }
        return Valid(ticks / TimeSpan.TicksPerSecond / elapsed / current.Cores * 100);
    }

    // Windows GPU 口径：同一物理引擎的进程占用相加，再取最忙的引擎；不同引擎不相加。
    internal static double? Gpu(Snapshot current, HashSet<int>? ids)
    {
        if (!current.GpuAvailable) return null;
        var engines = current.Engines.Where(e => ids == null || ids.Contains(e.ProcessId)).ToArray();
        if (engines.Any(e => !double.IsFinite(e.Percent) || e.Percent < 0)) return null;
        return Valid(engines.GroupBy(e => e.Engine).Select(g => g.Sum(e => e.Percent)).DefaultIfEmpty(0).Max());
    }

    internal static Snapshot Query(RemotePublishSettings settings, CancellationToken cancellation)
    {
        using var connection = new RemotePublishManager.RemoteConnection(settings, _ => false);
        using var registration = cancellation.Register(() => { try { connection.Ssh.Dispose(); } catch { } });
        connection.Ssh.Connect();
        using var command = connection.Ssh.CreateCommand(RemoteSshSelfCheckManager.BuildCommand(SampleScript));
        command.CommandTimeout = TimeSpan.FromSeconds(25);
        var json = command.Execute();
        if (command.ExitStatus != 0 || json.Length > 4 * 1024 * 1024) throw new IOException("监控采样失败。");
        var value = JsonSerializer.Deserialize<Snapshot>(json.Trim().TrimStart('\uFEFF')) ?? throw new IOException("采样为空。");
        if (value.Cores <= 0 || value.Processes == null || value.Engines == null) throw new IOException("采样格式无效。");
        return value;
    }

    internal const string SampleScript = """
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$cores=[int](Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
$processes=@(Get-CimInstance Win32_Process -Filter "Name LIKE '%.exe'" | ForEach-Object {
    [pscustomobject]@{ProcessId=[int]$_.ProcessId;CreatedUtc=$(if($null -ne $_.CreationDate){$_.CreationDate.ToUniversalTime().ToString('o')}else{''});Name=[string]$_.Name;CommandLine=[string]$_.CommandLine;ExecutablePath=[string]$_.ExecutablePath;CpuTicks=([double]$_.KernelModeTime+[double]$_.UserModeTime)}
})
$time=[DateTime]::UtcNow.ToString('o')
$total=$null
try {
    $cpu=Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'"
    if($null -ne $cpu.PercentProcessorTime){$total=[double]$cpu.PercentProcessorTime}
} catch {}
$gpu=$false
$engines=@()
try {
    $rows=@(Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -ErrorAction Stop)
    $engines=@($rows | ForEach-Object {
        if($_.Name -match '^pid_(\d+)_(.+)$') {[pscustomobject]@{ProcessId=[int]$Matches[1];Engine=[string]$Matches[2];Percent=[double]$_.UtilizationPercentage}}
    })
    $gpu=$engines.Count -gt 0
} catch {}
[pscustomobject]@{Time=$time;Cores=$cores;Processes=$processes;TotalCpu=$total;Engines=$engines;GpuAvailable=$gpu} | ConvertTo-Json -Depth 5 -Compress
""";

    public void Dispose() { _stop.Cancel(); }
}
