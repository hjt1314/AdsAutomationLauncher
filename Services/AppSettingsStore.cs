using System.Text.Json;

namespace AdsAutomationLauncher.Services;

/// <summary>应用设置。</summary>
public class AppSettings
{
    /// <summary>上次打包发布包的保存目录（记忆用）。</summary>
    public string LastPackageDir { get; set; } = "";

    /// <summary>固定打包保存目录（在设置里配置，优先级高于记忆目录）。</summary>
    public string PackageOutputDir { get; set; } = "";
}

/// <summary>
/// 设置读写：settings.json 保存在用户 LocalAppData。
/// 与 services.json 分开存储。
/// </summary>
public static class AppSettingsStore
{
    public static string SettingsPath
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AdsAutomationLauncher");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // 忽略，返回默认
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings,
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsPath, json);
    }
}
