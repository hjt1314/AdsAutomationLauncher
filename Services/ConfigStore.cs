using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>
/// 配置读写。
/// 加载优先级：exe 同目录的 services.json（配置跟随 exe，便于整目录拷贝迁移）
/// ＞ 用户 LocalAppData 中的 services.json。
/// 保存位置：用户 LocalAppData（保证 exe 目录只有 exe 一个文件）。
/// </summary>
public static class ConfigStore
{
    /// <summary>exe 同目录配置（可选，用于"配置跟着 exe 走"的迁移方式）。</summary>
    public static string PortableConfigPath =>
        Path.Combine(AppContext.BaseDirectory, "services.json");

    /// <summary>用户目录主配置。</summary>
    public static string ConfigPath
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AdsAutomationLauncher");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "services.json");
        }
    }

    /// <summary>读取配置：exe 同目录优先，其次用户目录，都没有则生成默认配置。</summary>
    public static List<ServiceConfig> Load() => Load(PortableConfigPath, ConfigPath);

    internal static List<ServiceConfig> Load(string portablePath, string configPath)
    {
        // 1) exe 同目录的便携配置优先（切机器时整个目录拷走即可）
        var portable = TryRead(portablePath);
        if (portable != null)
        {
            EnsureUniqueIds(portable);
            // 顺手同步一份到用户目录，作为主配置
            Save(portable, portablePath, configPath);
            return portable;
        }

        // 2) 用户目录主配置
        var user = TryRead(configPath);
        if (user != null)
        {
            EnsureUniqueIds(user);
            Save(user, portablePath, configPath);
            return user;
        }

        // 3) 首次运行：生成默认配置
        var defaults = GetDefaults();
        EnsureUniqueIds(defaults);
        Save(defaults, portablePath, configPath);
        return defaults;
    }

    /// <summary>
    /// 保存配置。始终写入用户目录主配置；若便携配置（exe 同目录）存在，
    /// 同步更新它，保证"配置跟着 exe 走"模式下拷走整个目录永远是最新配置。
    /// 保存前保证每个服务都有唯一 Id。
    /// </summary>
    public static void Save(List<ServiceConfig> services) => Save(services, PortableConfigPath, ConfigPath);

    internal static void Save(List<ServiceConfig> services, string portablePath, string configPath)
    {
        EnsureUniqueIds(services);
        var json = Serialize(services);
        // 先检查所有原文件，不能将损坏或不可读的配置当作首次使用并覆盖。
        var targets = (File.Exists(portablePath) ? new[] { portablePath, configPath } : new[] { configPath })
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var path in targets) _ = TryRead(path);
        var staged = new List<(string Path, string Pending)>();
        foreach (var path in targets)
        {
            if (File.Exists(path) && File.ReadAllText(path) == json) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var pending = path + ".pending-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(pending, json, new System.Text.UTF8Encoding(false));
            staged.Add((path, pending));
        }
        // 优先更新读取优先级最高的便携配置；每个文件原子替换并保留修改前备份。
        // 写入中断时保留 pending 文件，避免为了清理而丢失可恢复的数据。
        foreach (var (path, pending) in staged)
        {
            if (File.Exists(path))
                File.Replace(pending, path, path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N") + ".bak");
            else File.Move(pending, path);
        }
    }

    /// <summary>序列化为 JSON 字符串。</summary>
    public static string Serialize(List<ServiceConfig> services)
    {
        ValidateStructure(services);
        return JsonSerializer.Serialize(services, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>把 JSON 字符串解析为服务列表；失败返回 null。</summary>
    public static List<ServiceConfig>? Deserialize(string json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<ServiceConfig>>(json);
            if (list != null) ValidateStructure(list);
            return list;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 保证每个服务都有全局唯一 Id：缺失（旧配置/手动编辑）时生成，
    /// 重复的重新生成。Id 用于窗口标题标记，是检测服务实例的唯一依据。
    /// </summary>
    public static void EnsureUniqueIds(List<ServiceConfig> services)
    {
        ValidateStructure(services);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var svc in services)
        {
            if (string.IsNullOrWhiteSpace(svc.Id) || !used.Add(svc.Id))
                svc.Id = Guid.NewGuid().ToString("N");
            used.Add(svc.Id);
        }
    }

    private static void ValidateStructure(IReadOnlyList<ServiceConfig> services)
    {
        if (services == null) throw new InvalidDataException("服务配置必须是列表。");
        for (var i = 0; i < services.Count; i++)
        {
            var service = services[i];
            if (service == null || service.Publish == null || service.GitHub == null ||
                service.UpdateSkipPatterns == null || service.UpdateSkipPatterns.Any(pattern => pattern == null))
                throw new InvalidDataException($"第 {i + 1} 项服务包含空对象或空规则，请检查配置结构。");
            var remote = service.Publish;
            var github = service.GitHub;
            // 省略字段仍沿用模型默认值；显式 null 不传入界面、路径或命令处理。
            // Id 保留兼容旧配置的自动生成行为。
            if (new[] { service.Name, service.WorkingDirectory, service.Command, service.LocalSourceDir, service.ProjectPath,
                remote.LocalDirectory, remote.FrontendBuildCommand, remote.FrontendOutputDirectory, remote.Host, remote.Username,
                remote.ProtectedSecret, remote.PrivateKeyPath, remote.HostKeyFingerprint, remote.RemoteDirectory, remote.SftpParentDirectory,
                remote.DotNetPath, remote.DllPath, remote.ProcessName, remote.Arguments, remote.HealthCheckUrl,
                remote.InitialProcessCreatedUtc, remote.InitialExecutablePath,
                github.AccountId, github.Repository, github.Branch, github.Workflow, github.ProjectPath, github.ProjectInput, github.OtherInputsJson
            }.Any(value => value == null))
                throw new InvalidDataException($"第 {i + 1} 项服务包含 null 字符串；未填写的字段请使用空字符串或省略字段。");
        }
    }

    /// <summary>仅文件不存在时返回 null；损坏或无权读取时停止，保留原文件。</summary>
    private static List<ServiceConfig>? TryRead(string path)
    {
        try
        {
            return Deserialize(File.ReadAllText(path)) ?? throw new InvalidDataException(
                $"服务配置内容无效，原文件已保留：{path}\n请检查该文件或从 services.json.*.bak 恢复后重新打开程序。");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>默认配置：用户的两个服务，工作目录是占位符，需在配置页修改。</summary>
    public static List<ServiceConfig> GetDefaults() => new()
    {
        new ServiceConfig
        {
            Name = "Ads.Api",
            WorkingDirectory = @"C:\Services\Ads.Api",
            Command = "dotnet Ads.Automation.Api.dll --environment=Production",
        },
        new ServiceConfig
        {
            Name = "Ads.SyncJobService",
            WorkingDirectory = @"C:\Services\Ads.SyncJobService",
            Command = "dotnet Ads.Automation.SyncJobService.dll --environment=Production",
        },
    };
}
