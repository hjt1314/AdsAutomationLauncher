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
    public static List<ServiceConfig> Load()
    {
        // 1) exe 同目录的便携配置优先（切机器时整个目录拷走即可）
        var portable = TryRead(PortableConfigPath);
        if (portable != null)
        {
            EnsureUniqueIds(portable);
            // 顺手同步一份到用户目录，作为主配置
            Save(portable);
            return portable;
        }

        // 2) 用户目录主配置
        var user = TryRead(ConfigPath);
        if (user != null)
        {
            EnsureUniqueIds(user);
            Save(user);
            return user;
        }

        // 3) 首次运行：生成默认配置
        var defaults = GetDefaults();
        EnsureUniqueIds(defaults);
        Save(defaults);
        return defaults;
    }

    /// <summary>
    /// 保存配置。始终写入用户目录主配置；若便携配置（exe 同目录）存在，
    /// 同步更新它，保证"配置跟着 exe 走"模式下拷走整个目录永远是最新配置。
    /// 保存前保证每个服务都有唯一 Id。
    /// </summary>
    public static void Save(List<ServiceConfig> services)
    {
        EnsureUniqueIds(services);
        var json = Serialize(services);
        File.WriteAllText(ConfigPath, json);

        if (File.Exists(PortableConfigPath))
            File.WriteAllText(PortableConfigPath, json);
    }

    /// <summary>序列化为 JSON 字符串。</summary>
    public static string Serialize(List<ServiceConfig> services) =>
        JsonSerializer.Serialize(services, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>把 JSON 字符串解析为服务列表；失败返回 null。</summary>
    public static List<ServiceConfig>? Deserialize(string json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<ServiceConfig>>(json);
            return list is { Count: > 0 } ? list : null;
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
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var svc in services)
        {
            if (string.IsNullOrWhiteSpace(svc.Id) || !used.Add(svc.Id))
                svc.Id = Guid.NewGuid().ToString("N");
            used.Add(svc.Id);
        }
    }

    /// <summary>尝试读取文件并解析；不存在或损坏返回 null。</summary>
    private static List<ServiceConfig>? TryRead(string path)
    {
        try
        {
            if (File.Exists(path))
                return Deserialize(File.ReadAllText(path));
        }
        catch
        {
            // 忽略，回退
        }
        return null;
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
