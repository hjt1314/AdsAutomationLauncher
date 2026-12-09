namespace AdsAutomationLauncher.Models;

/// <summary>
/// 单个服务的启动配置。
/// </summary>
public class ServiceConfig
{
    /// <summary>唯一 ID（GUID），用于窗口标题标记，保证检测不依赖服务名。</summary>
    public string Id { get; set; } = "";

    /// <summary>服务显示名称，同时用作 cmd 窗口标题标记（用于存活/多开检测）。</summary>
    public string Name { get; set; } = "";

    /// <summary>工作目录，cmd 必须在该目录下启动。</summary>
    public string WorkingDirectory { get; set; } = "";

    /// <summary>完整命令，例如：dotnet Ads.Automation.Api.dll --environment=Production</summary>
    public string Command { get; set; } = "";

    /// <summary>本地源码目录，本地打包和“先构建源码再发布”共用。</summary>
    public string LocalSourceDir { get; set; } = "";

    /// <summary>后端项目路径（相对 LocalSourceDir 或完整 .csproj 路径）。空且只有一个项目时自动选择。</summary>
    public string ProjectPath { get; set; } = "";

    /// <summary>
    /// 更新压缩包时跳过覆盖的文件规则（每行一个，支持 * ? 通配符，匹配文件名或相对路径）。
    /// 例如：appsettings*.json、web.config、*.log
    /// </summary>
    public List<string> UpdateSkipPatterns { get; set; } = new();

    /// <summary>是否为标准的跳过配置（默认跳过常见的配置文件）。</summary>
    public bool SkipDefaultConfigs { get; set; } = true;

    /// <summary>远程发布独立配置；旧配置未包含此字段时保留原有本机行为。</summary>
    public RemotePublishSettings Publish { get; set; } = new();
    public GitHubPublishSettings GitHub { get; set; } = new();
}

public enum PublishKind { DotNet, StaticFiles }
public enum SshAuthenticationKind { Password, PrivateKey }

/// <summary>Windows 远程发布参数，支持已有产物或先构建本地源码。</summary>
public class RemotePublishSettings
{
    public PublishKind Kind { get; set; }
    public string LocalDirectory { get; set; } = "";
    /// <summary>旧配置缺省为直接打包，新建服务默认启用源码构建。</summary>
    public bool BuildBeforePublish { get; set; }
    public string FrontendBuildCommand { get; set; } = "";
    public string FrontendOutputDirectory { get; set; } = "dist";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = "";
    public SshAuthenticationKind Authentication { get; set; }
    /// <summary>Windows 当前用户 DPAPI 密文；迁移机器或账户后需重新输入密码/私钥口令。</summary>
    public string ProtectedSecret { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string HostKeyFingerprint { get; set; } = "";
    public string RemoteDirectory { get; set; } = "";
    /// <summary>远程目标父目录在 SFTP 中的路径；留空按 Windows OpenSSH 的 /D:/... 映射。</summary>
    public string SftpParentDirectory { get; set; } = "";
    public string DotNetPath { get; set; } = "dotnet";
    public string DllPath { get; set; } = "";
    /// <summary>自定义 EXE 进程名（不含扩展名）；留空在发布时跟随服务名称，不把自动名称写回配置。</summary>
    public string ProcessName { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string HealthCheckUrl { get; set; } = "";
    /// <summary>首次手动接管或最近一次发布成功确认的进程身份；PID 与创建时间配对，避免 PID 复用误判。</summary>
    public int InitialProcessId { get; set; }
    public string InitialProcessCreatedUtc { get; set; } = "";
    /// <summary>与已确认 PID、创建时间绑定的 EXE 完整路径；改名时用于识别原实例。</summary>
    public string InitialExecutablePath { get; set; } = "";

    public RemotePublishSettings Copy() => (RemotePublishSettings)MemberwiseClone();
}
