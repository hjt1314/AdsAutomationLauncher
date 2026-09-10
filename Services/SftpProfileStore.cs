using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>独立保存全局 SFTP 方案；每次更新保留旧文件，并拒绝覆盖无法读取的配置。</summary>
public class SftpProfileStore
{
    private readonly string _path;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SftpProfileStore(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "sftp-profiles.json"));
    }

    public List<SftpConnectionProfile> Load()
    {
        if (!File.Exists(_path)) return new();
        var profiles = JsonSerializer.Deserialize<List<SftpConnectionProfile>>(File.ReadAllText(_path, Encoding.UTF8), JsonOptions)
            ?? throw new InvalidDataException("SFTP 配置内容无效，原文件已保留。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name) ||
                !ids.Add(profile.Id) || !names.Add(profile.Name.Trim()))
                throw new InvalidDataException("SFTP 配置存在空名称或重复项，请检查原文件；未自动覆盖。");
        }
        return profiles;
    }

    public void Save(SftpConnectionProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 100 || profile.Name.Any(char.IsControl))
            throw new InvalidOperationException("请填写 1–100 个字符的配置名称，不能包含换行或控制字符。");
        var errors = RemotePublishManager.Validate(new ServiceConfig { Publish = profile.ToSettings() }, forPublish: false);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        // 多个启动器实例保存时先锁定并重读，防止用旧列表覆盖其他窗口新增的方案。
        using var gate = File.Open(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var profiles = Load();
        if (profiles.Any(item => item.Id != profile.Id && item.Name.Equals(profile.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("已存在同名 SFTP 配置，请更换名称，或在管理列表中编辑原配置。");
        var saved = SftpConnectionProfile.FromSettings(profile.Name, profile.ToSettings(), profile.Id);
        var index = profiles.FindIndex(item => item.Id == saved.Id);
        if (index < 0) profiles.Add(saved); else profiles[index] = saved;
        var revision = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..12];
        var pending = _path + ".pending-" + revision;
        File.WriteAllText(pending, JsonSerializer.Serialize(profiles, JsonOptions), new UTF8Encoding(false));
        if (File.Exists(_path))
        {
            var backups = Path.Combine(directory, "sftp-profile-backups");
            Directory.CreateDirectory(backups);
            File.Replace(pending, _path, Path.Combine(backups, "sftp-profiles-" + revision + ".json"));
        }
        else File.Move(pending, _path);
    }
}
