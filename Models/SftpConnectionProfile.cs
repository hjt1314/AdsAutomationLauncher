namespace AdsAutomationLauncher.Models;

/// <summary>可重复套用的连接方案；发布目录、构建方式和进程设置仍由服务分别保存。</summary>
public class SftpConnectionProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    public SshAuthenticationKind Authentication { get; set; }
    public string ProtectedSecret { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string HostKeyFingerprint { get; set; } = "";
    public string SftpParentDirectory { get; set; } = "";

    public static SftpConnectionProfile FromSettings(string name, RemotePublishSettings settings, string? id = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N"), Name = name.Trim(), Host = settings.Host, Port = settings.Port,
        Username = settings.Username, Authentication = settings.Authentication, ProtectedSecret = settings.ProtectedSecret,
        PrivateKeyPath = settings.PrivateKeyPath, HostKeyFingerprint = settings.HostKeyFingerprint,
        SftpParentDirectory = settings.SftpParentDirectory
    };

    /// <summary>只复制连接字段，避免切换服务器时覆盖服务的构建和发布目标。</summary>
    public void ApplyTo(RemotePublishSettings settings)
    {
        settings.Host = Host;
        settings.Port = Port;
        settings.Username = Username;
        settings.Authentication = Authentication;
        settings.ProtectedSecret = ProtectedSecret;
        settings.PrivateKeyPath = PrivateKeyPath;
        settings.HostKeyFingerprint = HostKeyFingerprint;
        settings.SftpParentDirectory = SftpParentDirectory;
    }

    public RemotePublishSettings ToSettings()
    {
        var settings = new RemotePublishSettings { Kind = PublishKind.StaticFiles };
        ApplyTo(settings);
        return settings;
    }

    public bool Matches(RemotePublishSettings settings) => Host == settings.Host && Port == settings.Port &&
        Username == settings.Username && Authentication == settings.Authentication && ProtectedSecret == settings.ProtectedSecret &&
        PrivateKeyPath == settings.PrivateKeyPath && HostKeyFingerprint == settings.HostKeyFingerprint &&
        SftpParentDirectory == settings.SftpParentDirectory;

    public override string ToString() => $"{Name}  ({Username}@{Host}:{Port})";
}
