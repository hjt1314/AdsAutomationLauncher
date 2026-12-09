using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;
using Renci.SshNet.Common;

namespace AdsAutomationLauncher.Services;

public record RemoteRuntimeStatus(string Text, string Detail, DateTime CheckedUtc)
{
    public static RemoteRuntimeStatus Create(string text, string detail) => new(text, detail, DateTime.UtcNow);
}

/// <summary>只读查询服务器进程；按连接分组，使用 DLL 参数或 EXE 完整路径及进程身份识别目标。</summary>
public static class RemoteRuntimeMonitor
{
    public static string ConfigurationKey(ServiceConfig service)
        => ConfigurationKey(RemotePublishManager.ResolveSettings(service));

    public static string ConfigurationKey(RemotePublishSettings settings)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings))));

    private static string ConnectionKey(RemotePublishSettings settings)
        => ConfigurationKey(new RemotePublishSettings {
            Host = settings.Host, Port = settings.Port, Username = settings.Username, Authentication = settings.Authentication,
            ProtectedSecret = settings.ProtectedSecret, PrivateKeyPath = settings.PrivateKeyPath, HostKeyFingerprint = settings.HostKeyFingerprint
        });

    public static Dictionary<string, RemoteRuntimeStatus> Query(IReadOnlyList<ServiceConfig> services)
    {
        var results = new ConcurrentDictionary<string, RemoteRuntimeStatus>();
        var ready = new List<ServiceConfig>();
        foreach (var service in services)
        {
            var p = service.Publish;
            if (p.Kind == PublishKind.StaticFiles) results[service.Id] = RemoteRuntimeStatus.Create("静态文件", "此条目没有独立 .NET 进程。");
            else if (string.IsNullOrWhiteSpace(p.Host)) results[service.Id] = RemoteRuntimeStatus.Create("未配置远程", "请填写服务器连接。");
            else if (string.IsNullOrWhiteSpace(p.HostKeyFingerprint)) results[service.Id] = RemoteRuntimeStatus.Create("待确认指纹", "请先在远程连接页测试并确认服务器指纹，再保存服务。");
            else
            {
                var errors = RemotePublishManager.Validate(service, forPublish: false);
                if (!RemotePublishManager.IsSafeRelativePath(p.DllPath) || !p.DllPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) errors.Add("请配置目标 DLL 相对路径。");
                if (!Path.IsPathFullyQualified(p.RemoteDirectory)) errors.Add("请配置服务器目标目录。");
                if (!string.IsNullOrWhiteSpace(p.HealthCheckUrl) && (!Uri.TryCreate(p.HealthCheckUrl, UriKind.Absolute, out var health) || health.Scheme is not ("http" or "https")))
                    errors.Add("健康检查仅支持 HTTP/HTTPS。");
                if (errors.Count > 0) results[service.Id] = RemoteRuntimeStatus.Create("配置不完整", string.Join("\n", errors));
                else ready.Add(service);
            }
        }
        Parallel.ForEach(ready.GroupBy(service => ConnectionKey(service.Publish)), new ParallelOptions { MaxDegreeOfParallelism = 3 }, group =>
        {
            List<RemoteProcessInfo> processes;
            try { processes = RemotePublishManager.GetProcesses(group.First().Publish, _ => false); }
            catch (Exception ex)
            {
                foreach (var service in group) results[service.Id] = Failure(ex);
                return;
            }
            foreach (var service in group)
            {
                try
                {
                    var status = Match(RemotePublishManager.ResolveSettings(service), processes);
                    if (status.Text.StartsWith("运行中", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(service.Publish.HealthCheckUrl))
                    {
                        var health = RemotePublishManager.CheckRemoteHealth(service.Publish);
                        status = RemoteRuntimeStatus.Create(health.Success ? status.Text.Replace("运行中", "健康正常") : "健康检查失败",
                            status.Detail + "\n" + health.Message);
                    }
                    results[service.Id] = status;
                }
                catch (Exception ex) { results[service.Id] = Failure(ex); }
            }
        });
        return results.ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public static RemoteRuntimeStatus Failure(Exception ex)
    {
        var detail = ex.Message;
        var denied = detail.Contains("拒绝访问") || detail.Contains("权限不足") ||
            detail.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || detail.Contains("Access denied", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("0x80070005", StringComparison.OrdinalIgnoreCase) || detail.Contains("0x80041003", StringComparison.OrdinalIgnoreCase);
        var text = ex is SshAuthenticationException ? "认证失败" : denied ? "权限不足" :
            ex is SshConnectionException or SshOperationTimeoutException or System.Net.Sockets.SocketException ? "连接失败" : "查询失败";
        return RemoteRuntimeStatus.Create(text, detail);
    }

    public static RemoteRuntimeStatus Match(RemotePublishSettings settings, IReadOnlyList<RemoteProcessInfo> processes)
        => Match(settings, processes, out _);

    internal static RemoteRuntimeStatus Match(RemotePublishSettings settings, IReadOnlyList<RemoteProcessInfo> processes,
        out List<RemoteProcessInfo> matches)
    {
        matches = new();
        var target = Path.GetFullPath(Path.Combine(settings.RemoteDirectory, settings.DllPath));
        var executable = Path.GetFullPath(Path.Combine(settings.RemoteDirectory, RemotePublishManager.ExecutableRelativePath(settings)));
        var defaultExecutable = Path.ChangeExtension(target, ".exe");
        var absolute = new List<RemoteProcessInfo>();
        var relative = new List<RemoteProcessInfo>();
        foreach (var process in processes)
        {
            if (!string.IsNullOrEmpty(process.Name) && !process.Name.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var selected = process.ProcessId == settings.InitialProcessId && SameCreation(process.CreatedUtc, settings.InitialProcessCreatedUtc)
                    && !string.IsNullOrEmpty(settings.InitialExecutablePath)
                    && string.Equals(Path.GetDirectoryName(settings.InitialExecutablePath), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase);
                var candidate = process.Name.Equals(Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase)
                    || process.Name.Equals(Path.GetFileName(defaultExecutable), StringComparison.OrdinalIgnoreCase)
                    || process.Name.Equals(Path.GetFileName(settings.InitialExecutablePath), StringComparison.OrdinalIgnoreCase) || selected;
                if (!candidate) continue;
                if (string.IsNullOrWhiteSpace(process.ExecutablePath))
                    return RemoteRuntimeStatus.Create("查询受限", "无法读取候选 EXE 完整路径，不能可靠确认目标状态。");
                if (!selected && process.ExecutablePath.Equals(settings.InitialExecutablePath, StringComparison.OrdinalIgnoreCase)
                    && !process.ExecutablePath.Equals(executable, StringComparison.OrdinalIgnoreCase)
                    && !process.ExecutablePath.Equals(defaultExecutable, StringComparison.OrdinalIgnoreCase))
                    return RemoteRuntimeStatus.Create("待选择进程", "原命名 EXE 的进程身份已变化，请在服务配置中重新选择现有进程。");
                if (process.ExecutablePath.Equals(executable, StringComparison.OrdinalIgnoreCase)
                    || process.ExecutablePath.Equals(defaultExecutable, StringComparison.OrdinalIgnoreCase)
                    || selected && process.ExecutablePath.Equals(settings.InitialExecutablePath, StringComparison.OrdinalIgnoreCase)) absolute.Add(process);
                continue;
            }
            if (string.IsNullOrWhiteSpace(process.CommandLine)) return RemoteRuntimeStatus.Create("查询受限", "无法读取部分 dotnet 进程命令行，不能可靠确认目标状态。");
            var parts = SplitCommandLine(process.CommandLine);
            var index = parts.Length > 1 && parts[1].Equals("exec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
            if (parts.Length <= index) continue;
            var dll = parts[index];
            if (Path.IsPathRooted(dll))
            {
                if (Path.GetFullPath(dll).Equals(target, StringComparison.OrdinalIgnoreCase)) absolute.Add(process);
            }
            else if (dll.Replace('/', '\\').Equals(settings.DllPath.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)) relative.Add(process);
        }
        var chosen = relative.Where(process => process.ProcessId == settings.InitialProcessId && SameCreation(process.CreatedUtc, settings.InitialProcessCreatedUtc));
        matches = absolute.Concat(chosen).ToList();
        if (matches.Count == 0 && relative.Count > 0)
            return RemoteRuntimeStatus.Create("待选择进程", "发现相对路径启动的同名 DLL，需在服务配置中选择实际进程。候选 PID：" + string.Join(", ", relative.Select(p => p.ProcessId)));
        if (matches.Count == 0) return RemoteRuntimeStatus.Create("未运行", "服务器查询成功，未找到目标 DLL 进程：" + target);
        var details = "目标：" + target + "\n" + string.Join("\n", matches.Select(p => "PID " + p.ProcessId + "；创建时间 " + p.CreatedUtc));
        return RemoteRuntimeStatus.Create(matches.Count == 1 ? "运行中 · " + matches[0].ProcessId : "多个实例（" + matches.Count + "）", details);
    }

    private static bool SameCreation(string left, string right)
        => DateTimeOffset.TryParse(left, out var a) && DateTimeOffset.TryParse(right, out var b) && a == b;

    /// <summary>仅成功且目标配置未改变时回填发布确认的新进程；失败和待确认结果不写入。</summary>
    public static bool ApplyPublishedProcess(RemotePublishSettings current, RemotePublishSettings published, RemotePublishResult result)
    {
        if (!result.Success || result.Pending || current.Kind != PublishKind.DotNet || result.ApplicationPid <= 0 ||
            !DateTimeOffset.TryParse(result.ApplicationCreatedUtc, out _) || ConfigurationKey(current) != ConfigurationKey(published)) return false;
        current.InitialProcessId = result.ApplicationPid;
        current.InitialProcessCreatedUtc = result.ApplicationCreatedUtc;
        current.InitialExecutablePath = result.ApplicationExecutablePath;
        return true;
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string command, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);
    private static string[] SplitCommandLine(string command)
    {
        var pointer = CommandLineToArgvW(command, out var count);
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("无法解析服务器进程命令行。");
        try
        {
            var parts = new string[count];
            for (var i = 0; i < count; i++) parts[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)) ?? "";
            return parts;
        }
        finally { LocalFree(pointer); }
    }
}
