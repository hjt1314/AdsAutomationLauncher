using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AdsAutomationLauncher.Models;
using Renci.SshNet;

namespace AdsAutomationLauncher.Services;

public class RemotePublishResult
{
    public bool Success { get; set; }
    public bool Pending { get; set; }
    public string Message { get; set; } = "";
    public string LocalPackagePath { get; set; } = "";
    public string RemoteRunDirectory { get; set; } = "";
    public int ApplicationPid { get; set; }
    public string ApplicationCreatedUtc { get; set; } = "";
    public string ApplicationExecutablePath { get; set; } = "";
}

public class RemoteProcessInfo
{
    public int ProcessId { get; set; }
    public string CreatedUtc { get; set; } = "";
    public string CommandLine { get; set; } = "";
    public string Name { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public override string ToString() => $"PID {ProcessId}  {CommandLine}";
}

/// <summary>
/// Windows 远程发布与独立 .NET 重启。文件使用 SFTP，命令使用 SSH；
/// 后端由原生独立进程完成切换，前端在 SSH 会话执行；断线后不重复发布或宣称成功。
/// </summary>
public static class RemotePublishManager
{
    private static readonly byte[] SecretEntropy = Encoding.UTF8.GetBytes("AdsAutomationLauncher.RemotePublish.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string ProtectSecret(string secret)
        => string.IsNullOrEmpty(secret) ? "" : Convert.ToBase64String(
            ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), SecretEntropy, DataProtectionScope.CurrentUser));

    public static string UnprotectSecret(string encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(encrypted), SecretEntropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException("无法解密连接密码，请在当前 Windows 用户下重新输入并保存。");
        }
    }

    /// <summary>相对发布文件路径必须保持在目标目录内，禁止 NTFS 数据流、设备名及尾随点/空格。</summary>
    public static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':')) return false;
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase))
                return false;
        }
        return true;
    }

    internal const string ProcessNameError = "进程名须以文字、数字或下划线开头，可含中文、字母、数字、空格、点、横线和下划线，最多 64 字符；不能以点或空格结尾，不含 .exe，不能使用 dotnet 或 Windows 保留名称。请调整服务名称或填写自定义进程名称。";

    /// <summary>按当前服务名称解析默认进程名；返回副本，避免把自动名称固化为手动覆盖。</summary>
    public static RemotePublishSettings ResolveSettings(ServiceConfig service)
    {
        var settings = (service.Publish ?? new RemotePublishSettings()).Copy();
        if (settings.Kind == PublishKind.DotNet && string.IsNullOrWhiteSpace(settings.ProcessName))
            settings.ProcessName = (service.Name ?? "").Trim();
        return settings;
    }

    public static bool IsValidProcessName(string name)
        => string.IsNullOrEmpty(name) || (Regex.IsMatch(name, @"^[\p{L}\p{N}_][\p{L}\p{N} ._-]{0,63}$") &&
            !name.EndsWith('.') && !name.EndsWith(' ') && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) && IsSafeRelativePath(name + ".exe"));

    internal static string ExecutableRelativePath(RemotePublishSettings settings)
        => string.IsNullOrEmpty(settings.ProcessName) ? Path.ChangeExtension(settings.DllPath, ".exe")
            : Path.Combine(Path.GetDirectoryName(settings.DllPath) ?? "", settings.ProcessName + ".exe");

    public static List<string> Validate(ServiceConfig svc, bool forPublish = true, bool restartOnly = false, bool stopOnly = false)
    {
        var p = ResolveSettings(svc);
        var errors = new List<string>();
        if (!Enum.IsDefined(p.Kind) || !Enum.IsDefined(p.Authentication)) errors.Add("发布类型或登录方式无效。");
        if (string.IsNullOrWhiteSpace(p.Host) || p.Host.Any(char.IsWhiteSpace)) errors.Add("请填写服务器地址（不带协议和路径）。");
        if (p.Port < 1 || p.Port > 65535) errors.Add("端口必须在 1–65535 之间。");
        if (string.IsNullOrWhiteSpace(p.Username)) errors.Add("请填写登录账号。");
        if (p.Authentication == SshAuthenticationKind.Password && string.IsNullOrEmpty(p.ProtectedSecret))
            errors.Add("请填写登录密码。");
        if (p.Authentication == SshAuthenticationKind.PrivateKey && !File.Exists(p.PrivateKeyPath))
            errors.Add("请选择存在的私钥文件。");
        if (!string.IsNullOrWhiteSpace(p.HostKeyFingerprint) &&
            !Regex.IsMatch(p.HostKeyFingerprint.Trim(), @"^SHA256:[A-Za-z0-9+/]{43}=?$"))
            errors.Add("服务器指纹应为 SHA256: 开头的完整指纹。");
        if (p.Kind == PublishKind.DotNet && !IsValidProcessName(p.ProcessName)) errors.Add(ProcessNameError);
        if (!forPublish) return errors;
        if (p.Kind == PublishKind.DotNet && string.IsNullOrWhiteSpace(p.ProcessName)) errors.Add("请填写服务名称或自定义进程名称。");
        if ((restartOnly || stopOnly) && p.Kind != PublishKind.DotNet) errors.Add("只有 .NET 后端支持远端启停。");
        if (!restartOnly && !stopOnly)
        {
            if (p.BuildBeforePublish) errors.AddRange(LocalBuildManager.ValidatePublishSource(svc));
            else if (!Directory.Exists(p.LocalDirectory)) errors.Add("已有文件目录不存在；从源码发布请在“本地构建”选择“先构建源码再发布”。");
        }
        try
        {
            if (!Regex.IsMatch(p.RemoteDirectory ?? "", @"^[A-Za-z]:[\\/]") ||
                p.RemoteDirectory!.Contains('"') || p.RemoteDirectory.Any(c => c < 32))
                throw new ArgumentException();
            var target = Path.GetFullPath(p.RemoteDirectory);
            if (target.TrimEnd('\\', '/') == Path.GetPathRoot(target)!.TrimEnd('\\', '/') ||
                !IsSafeRelativePath(target[3..].TrimEnd('\\', '/')))
                throw new ArgumentException();
        }
        catch { errors.Add(@"远程目录必须是具体 Windows 目录，例如 D:\Services\Ads.Api，不能是磁盘根目录或特殊路径。"); }
        if (p.Kind == PublishKind.DotNet)
        {
            if (!IsSafeRelativePath(p.DllPath) || !p.DllPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                errors.Add("目标 DLL 必须是发布目录内的相对 .dll 路径。");
            if (!stopOnly && (string.IsNullOrEmpty(p.ProcessName) || restartOnly && string.IsNullOrWhiteSpace(svc.Publish.ProcessName)) && (string.IsNullOrWhiteSpace(p.DotNetPath) || p.DotNetPath.Contains('"') || p.DotNetPath.Any(c => c < 32)))
                errors.Add("请填写 dotnet 或服务器上的 dotnet.exe 完整路径。");
            if ((p.Arguments ?? "").Any(c => c < 32)) errors.Add("启动参数不能包含换行或控制字符。");
        }
        if (!string.IsNullOrWhiteSpace(p.HealthCheckUrl) &&
            (!Uri.TryCreate(p.HealthCheckUrl, UriKind.Absolute, out var health) || health.Scheme is not ("http" or "https")))
            errors.Add("健康检查地址必须是 http/https 地址（由服务器访问）。");
        return errors;
    }

    public static string TestConnection(RemotePublishSettings p, Func<string, bool> trustHost)
        => TestConnection(p, trustHost, null);

    private static string TestConnection(RemotePublishSettings p, Func<string, bool> trustHost, Action<string>? log)
    {
        using var connection = log == null ? new RemoteConnection(p, trustHost) : ConnectForPublish(p, trustHost, log);
        if (log == null) connection.Connect();
        try
        {
            RunPowerShell(connection.Ssh, "if ($env:OS -ne 'Windows_NT') { throw '服务器不是 Windows。' }");
        }
        catch (RemoteCommandException ex)
        {
            throw new InvalidOperationException("SSH / SFTP 已连接，但 Windows PowerShell 检查失败：" + ex.Message +
                "\n请确认该账号允许执行 SSH 命令，而不只是 SFTP 文件传输。", ex);
        }
        if (p.Kind == PublishKind.StaticFiles)
            return "SFTP、SSH 和 Windows PowerShell 可用。前端发布无需 WMI 进程权限；目录读写权限将在发布时检查。";
        try
        {
            RunPowerShell(connection.Ssh, "Get-CimInstance Win32_Process -Filter \"Name='dotnet.exe'\" -ErrorAction Stop | Out-Null");
        }
        catch (RemoteCommandException ex)
        {
            throw new InvalidOperationException("SSH / SFTP 已连接，但后端 WMI 进程查询失败：" + ex.Message +
                "\n后端账号还需要查询、创建和停止目标进程的权限；前端静态文件不需要这些权限。", ex);
        }
        return "SFTP、SSH、Windows PowerShell 和后端 WMI 查询通过；目标进程启停及目录读写权限将在发布时检查。";
    }

    public static List<RemoteProcessInfo> GetProcesses(RemotePublishSettings p, Func<string, bool> trustHost)
    {
        using var connection = new RemoteConnection(p, trustHost);
        connection.Connect();
        var json = RunPowerShell(connection.Ssh, """
            $items = @(Get-CimInstance Win32_Process -Filter "Name LIKE '%.exe'" | ForEach-Object {
                [pscustomobject]@{
                    ProcessId = [int]$_.ProcessId
                    CreatedUtc = $(if ($null -ne $_.CreationDate) { $_.CreationDate.ToUniversalTime().ToString('o') } else { '' })
                    CommandLine = [string]$_.CommandLine
                    Name = [string]$_.Name
                    ExecutablePath = [string]$_.ExecutablePath
                }
            })
            ConvertTo-Json -InputObject $items -Compress
            """);
        return JsonSerializer.Deserialize<List<RemoteProcessInfo>>(json, JsonOptions) ?? new();
    }

    public static (bool Success, string Message) CheckRemoteHealth(RemotePublishSettings settings)
    {
        using var connection = new RemoteConnection(settings, _ => false);
        connection.Connect();
        var json = RunPowerShell(connection.Ssh, DecodeValue("healthUrl", settings.HealthCheckUrl) + """
            try {
                $response = Invoke-WebRequest -Uri $healthUrl -UseBasicParsing -TimeoutSec 4 -ErrorAction Stop
                @{ Success = ($response.StatusCode -ge 200 -and $response.StatusCode -lt 300); Message = ('HTTP ' + $response.StatusCode) } | ConvertTo-Json -Compress
            } catch {
                @{ Success = $false; Message = $_.Exception.Message } | ConvertTo-Json -Compress
            }
            """);
        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("Success").GetBoolean(), document.RootElement.GetProperty("Message").GetString() ?? "");
    }

    /// <summary>同步执行供后台任务调用。trustHost 仅用于首次指纹确认，已保存指纹不允许自动替换。</summary>
    /// <param name="packageReady">构建锁释放且 ZIP 校验成功后通知调用方；异常只记日志，不改变发布结果。</param>
    /// <param name="agentRetention">仅 Agent 显式启用成功后的解压副本回收；默认保持桌面保留行为。</param>
    public static RemotePublishResult Publish(ServiceConfig svc, string packageDirectory,
        Func<string, bool> trustHost, Action<string> log, Action<BuildResult>? packageReady = null, bool agentRetention = false)
        => Execute(svc, packageDirectory, trustHost, log, restartOnly: false, packageReady: packageReady, agentRetention: agentRetention);

    /// <summary>使用原发布器更新批次服务，服务目录租约阻止其他新版客户端插入发布。</summary>
    /// <param name="packageReady">本方法实际构建时才触发；直接发布既有产物时不调用。</param>
    /// <param name="agentRetention">仅 Agent 显式启用成功后的解压副本回收。</param>
    public static RemotePublishResult PublishForRelease(ServiceConfig svc, string packageDirectory, string releaseId, Action<string> log, Action<string> prepared,
        Action<BuildResult>? packageReady = null, bool agentRetention = false)
        => Execute(svc, packageDirectory, _ => false, log, restartOnly: false, releaseId: releaseId, prepared: prepared, packageReady: packageReady, agentRetention: agentRetention);

    public static string PreflightForRelease(RemotePublishSettings settings, Action<string> log)
        => TestConnection(settings.Copy(), _ => false, log);

    /// <summary>只读取原批次状态；运行中或状态缺失均保留 Pending，不重发发布命令。</summary>
    public static RemotePublishResult QueryForRelease(RemotePublishSettings settings, string runDirectory, string releaseId)
    {
        try
        {
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.RemoteDirectory));
            var stage = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-publish");
            if (!Guid.TryParse(releaseId, out _) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(runDirectory)), stage, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            using var connection = new RemoteConnection(settings.Copy(), _ => false); connection.Connect();
            var text = RunPowerShell(connection.Ssh, PathHelpers + DecodeValue("run", runDirectory) + DecodeValue("releaseId", releaseId) + """
Assert-SafeTree $run
$request=[IO.File]::ReadAllText((Join-Path $run 'request.json'),[Text.Encoding]::UTF8)|ConvertFrom-Json
if($request.ReleaseId -cne $releaseId){throw 'ReleaseIdentityMismatch'}
$state=[IO.File]::ReadAllText((Join-Path $run 'status.json'),[Text.Encoding]::UTF8)|ConvertFrom-Json
@{State=$state.State}|ConvertTo-Json -Compress
""");
            using var data = JsonDocument.Parse(text); var state = data.RootElement.GetProperty("State").GetString();
            return new() { Success = state == "Succeeded", Pending = state is not ("Succeeded" or "Failed"), RemoteRunDirectory = runDirectory,
                Message = state == "Succeeded" ? "原服务器发布任务已确认成功。" : state == "Failed" ? "原服务器发布任务已确认失败，可以按原版本重试。" : "原服务器任务仍在运行或结果待确认。" };
        }
        catch { return new() { Pending = true, RemoteRunDirectory = runDirectory, Message = "原服务器发布任务尚不能确认，未重新发布。" }; }
    }

    /// <summary>使用远端现有文件启动未运行的 .NET 程序或重启唯一匹配实例；不构建或上传业务文件，结果未知时不自动重试。</summary>
    public static RemotePublishResult Restart(ServiceConfig svc, Func<string, bool> trustHost, Action<string> log)
        => Execute(svc, "", trustHost, log, restartOnly: true);

    /// <summary>只停止唯一、身份明确的远端实例；已停止视为成功，失败不重新启动，结果未知不重试。</summary>
    public static RemotePublishResult Stop(ServiceConfig svc, Func<string, bool> trustHost, Action<string> log)
        => Execute(svc, "", trustHost, log, restartOnly: false, stopOnly: true);

    private static RemotePublishResult Execute(ServiceConfig svc, string packageDirectory,
        Func<string, bool> trustHost, Action<string> log, bool restartOnly, string? releaseId = null, Action<string>? prepared = null,
        Action<BuildResult>? packageReady = null, bool agentRetention = false, bool stopOnly = false)
    {
        var operation = stopOnly ? "停止" : restartOnly ? "重启" : "发布";
        var controlOnly = restartOnly || stopOnly;
        var result = new RemotePublishResult();
        var started = false;
        BackendWorkerLaunch? backendLaunch = null;
        try
        {
            var errors = Validate(svc, restartOnly: restartOnly, stopOnly: stopOnly);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
            var p = ResolveSettings(svc);
            var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..12];
            var files = new List<PackageFile>();
            BuildResult? completedBuild = null;
            var packageHash = "";
            if (!controlOnly)
            {
                var sourceDirectory = p.BuildBeforePublish ? svc.LocalSourceDir : p.LocalDirectory;
                var sourceRoot = Path.GetFullPath(sourceDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var outputRoot = Path.GetFullPath(packageDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (outputRoot.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("打包保存目录不能位于本地打包目录内，请在设置中选择其他保存目录。");
                if (p.Kind == PublishKind.DotNet)
                {
                    log("正在预检后端 SSH / SFTP 与 WMI 查询权限，尚未构建或上传。");
                    try { log(TestConnection(p, trustHost, log)); }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("后端发布预检未通过，未开始本地构建、打包或上传。\n" + ex.Message, ex);
                    }
                }
                Directory.CreateDirectory(packageDirectory);
                var safeName = string.Concat(svc.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                result.LocalPackagePath = Path.Combine(packageDirectory, $"{safeName}-{runId}.zip");
                UpdateResult package;
                if (p.BuildBeforePublish)
                {
                    var built = LocalBuildManager.BuildPublishPackage(svc, result.LocalPackagePath, log);
                    if (!built.Success)
                        throw new InvalidOperationException("本地构建或打包失败，未上传文件：\n" + string.Join("\n", built.Errors));
                    package = new UpdateResult { Copied = built.Copied, Skipped = built.Skipped, Failed = built.Failed };
                    completedBuild = built;
                }
                else
                {
                    log("正在打包已构建目录：" + p.LocalDirectory);
                    package = UpdateManager.CreatePackage(p.LocalDirectory, result.LocalPackagePath, svc, forRemotePublish: true);
                    if (package.Failed > 0) throw new InvalidOperationException("打包失败，未上传文件：\n" + string.Join("\n", package.Errors));
                    if (package.Copied == 0)
                        throw new InvalidOperationException($"发布包为空，跳过 {package.Skipped} 个文件。当前是直接打包已有文件模式；如需从源码构建，请在“本地构建”选择“先构建源码再发布”。");
                }
                if (p.Kind == PublishKind.DotNet && !string.IsNullOrEmpty(p.ProcessName))
                    PrepareNamedExecutable(result.LocalPackagePath, p);
                using (var archive = ZipFile.OpenRead(result.LocalPackagePath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (!IsSafeRelativePath(entry.FullName)) throw new InvalidOperationException("不支持的发布文件路径：" + entry.FullName);
                        using var entryStream = entry.Open();
                        files.Add(new PackageFile(entry.FullName, Convert.ToHexString(SHA256.HashData(entryStream)), entry.Length));
                    }
                }
                if (p.Kind == PublishKind.DotNet &&
                    !files.Any(f => f.Path.Equals(p.DllPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("发布包中没有配置的目标 DLL：" + p.DllPath);
                using (var packageStream = File.OpenRead(result.LocalPackagePath))
                    packageHash = Convert.ToHexString(SHA256.HashData(packageStream));
                log($"打包完成：{package.Copied} 个文件，跳过 {package.Skipped}；发布包保留在 {result.LocalPackagePath}");
                // 构建方法已释放文件和前端锁，完整 ZIP 已逐项读取并计算哈希，此时才允许调用方回收独占工作区。
                if (completedBuild != null && packageReady != null)
                    try { packageReady(completedBuild); }
                    catch (Exception ex)
                    {
                        try { log("构建工作区清理未完成，已保留发布包：" + ex.Message); }
                        catch { /* 清理日志写入失败也不能改变已校验的发布流程。 */ }
                    }
            }

            using var connection = controlOnly ? new RemoteConnection(p, trustHost) : ConnectForPublish(p, trustHost, log);
            if (controlOnly) connection.Connect();
            log("SFTP / SSH 已连接，正在准备服务器临时目录。");
            var target = Path.GetFullPath(p.RemoteDirectory).TrimEnd('\\', '/');
            var parent = Path.GetDirectoryName(target)!;
            var stageName = "." + Path.GetFileName(target) + ".ads-publish";
            var stageRoot = Path.Combine(parent, stageName);
            var runDirectory = Path.Combine(stageRoot, runId);
            result.RemoteRunDirectory = runDirectory;
            var sftpParent = string.IsNullOrWhiteSpace(p.SftpParentDirectory)
                ? "/" + parent.Replace('\\', '/').TrimEnd('/')
                : p.SftpParentDirectory.Replace('\\', '/').TrimEnd('/');
            var sftpRun = $"{sftpParent}/{stageName}/{runId}";
            RunPowerShell(connection.Ssh, PathHelpers + DecodeValue("remoteTarget", target) +
                DecodeValue("runDirectory", runDirectory) + """
                Assert-SafeTree $remoteTarget
                Assert-SafeTree $runDirectory
                if (Test-Path -LiteralPath $runDirectory) { throw '发布临时目录已经存在。' }
                [System.IO.Directory]::CreateDirectory($runDirectory) | Out-Null
                """);
            if (!connection.Sftp.Exists(sftpRun))
                throw new InvalidOperationException("SFTP 路径与 Windows 目录不对应，请配置“目标父目录的 SFTP 路径”。服务器临时目录：" + runDirectory);
            var request = new
            {
                RemoteDirectory = target, Backend = p.Kind == PublishKind.DotNet, RestartOnly = restartOnly, StopOnly = stopOnly, ReleaseId = releaseId ?? "", Files = files, AgentRetention = agentRetention,
                ExpectedPackageHash = packageHash, p.DotNetPath, p.DllPath, p.ProcessName, p.Arguments, p.HealthCheckUrl,
                AutomaticProcessName = string.IsNullOrWhiteSpace(svc.Publish.ProcessName),
                p.InitialProcessId, p.InitialProcessCreatedUtc, p.InitialExecutablePath
            };
            var lastPercent = -10;
            if (!controlOnly)
                using (var uploadStream = File.OpenRead(result.LocalPackagePath))
                {
                    var length = uploadStream.Length;
                    connection.Sftp.UploadFile(uploadStream, sftpRun + "/package.zip", false, sent =>
                    {
                        var percent = (int)(sent * 100 / (ulong)Math.Max(1, length));
                        if (percent >= lastPercent + 10 || percent == 100 && lastPercent != 100)
                        {
                            lastPercent = percent;
                            log($"上传发布包：{percent}%");
                        }
                    });
                }
            UploadText(connection.Sftp, sftpRun + "/request.json", JsonSerializer.Serialize(request));
            // Windows PowerShell 5.1 用 BOM 识别中文脚本；请求 JSON 使用显式 UTF-8 读取。
            if (p.Kind == PublishKind.DotNet)
            {
                if (!stopOnly) UploadText(connection.Sftp, sftpRun + "/cleanup-runtime-logs.ps1", PathHelpers + RemoteRuntimeLogCleanup.Script, withBom: true);
                // 原生定义通过文件传输，避免把 Add-Type 源码塞入 Windows 命令行。
                UploadText(connection.Sftp, sftpRun + "/launch-worker.ps1", BuildBackendWorkerLaunchScript(runDirectory), withBom: true);
            }
            UploadText(connection.Sftp, sftpRun + "/deploy.ps1", PathHelpers + RemoteProcessLogging.Script + WorkerScript +
                (stopOnly ? "" : RemotePublishCleanupManager.PayloadCleanupScript + RemoteRuntimeLogCleanup.LaunchScript), withBom: true);
            log(controlOnly ? operation + "请求已准备；仅上传执行脚本和请求记录，不更新业务文件。" : "上传完成；服务器将校验、预解压，再开始备份更新。");
            prepared?.Invoke(runDirectory);
            var workerScript = BuildWorkerLaunchScript(p.Kind, runDirectory);
            using var frontendWorker = p.Kind == PublishKind.StaticFiles
                ? CreatePowerShellCommand(connection.Ssh, workerScript, TimeSpan.FromMinutes(20))
                : null;
            Task? frontendExecution = null;
            started = true; // 启动请求发出后若响应丢失，按结果未知处理，避免重复发布。
            if (frontendWorker != null)
            {
                frontendExecution = frontendWorker.ExecuteAsync(CancellationToken.None);
                // 退出或断线后也观察异步异常；是否成功始终以服务器最终状态为准。
                _ = frontendExecution.ContinueWith(task => { _ = task.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                log("前端更新已通过 SSH 开始执行，请保持启动器和网络连接；无需 WMI 进程权限。");
            }
            else
            {
                var commandResult = RunPowerShell(connection.Ssh, workerScript);
                backendLaunch = ParseBackendWorkerLaunch(commandResult, runDirectory);
                if (backendLaunch.State != "Committed")
                {
                    result.Pending = backendLaunch.State != "Failed";
                    result.Message = backendLaunch.Message;
                    log(result.Message);
                    return result;
                }
                log($"远程{operation}任务已启动，方式：原生进程；PID：{backendLaunch.WorkerPid}；创建时间：{backendLaunch.WorkerCreatedUtc}；启动日志：{backendLaunch.LogDirectory}");
            }
            var seenLines = 0;
            var frontendExitObserved = false;
            var deadline = DateTime.UtcNow.AddMinutes(20);
            var nextBackendProbeUtc = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(1000);
                RemoteState? state = null;
                if (connection.Sftp.Exists(sftpRun + "/status.json"))
                {
                    try { state = JsonSerializer.Deserialize<RemoteState>(connection.Sftp.ReadAllText(sftpRun + "/status.json"), JsonOptions); }
                    catch (JsonException) { } // 正在写入状态时下一次再读，不触发重复发布。
                }
                if (state != null)
                {
                    foreach (var line in state.Lines.Skip(seenLines)) log(line);
                    seenLines = state.Lines.Length;
                    if (state.State is "Succeeded" or "Failed" &&
                        (frontendExecution == null || frontendExecution.IsCompleted))
                    {
                        result.Success = state.State == "Succeeded";
                        result.Message = state.Message;
                        if (result.Success && p.Kind == PublishKind.DotNet)
                        {
                            result.ApplicationPid = state.ApplicationPid;
                            result.ApplicationCreatedUtc = state.ApplicationCreatedUtc;
                            result.ApplicationExecutablePath = state.ApplicationExecutablePath;
                        }
                        log(result.Message);
                        return result;
                    }
                }
                if (frontendExecution?.IsCompleted == true)
                {
                    frontendExecution.GetAwaiter().GetResult();
                    try { CheckPowerShellExit(frontendWorker!); }
                    catch (RemoteCommandException ex) { throw new IOException("前端 SSH 更新命令退出：" + ex.Message, ex); }
                    // 命令可能恰在本轮读取状态后退出，再读一次最终状态以消除时序差。
                    if (frontendExitObserved)
                        throw new IOException("前端更新命令已退出，但没有可确认的最终状态，文件可能已部分更新。");
                    frontendExitObserved = true;
                }
                if (backendLaunch != null && DateTime.UtcNow >= nextBackendProbeUtc)
                {
                    nextBackendProbeUtc = DateTime.UtcNow.AddSeconds(10);
                    var probe = RunPowerShell(connection.Ssh, BuildBackendWorkerProbeScript(runDirectory,
                        backendLaunch.WorkerPid, backendLaunch.WorkerCreatedUtc));
                    var uncertain = ParseBackendWorkerProbe(probe, runDirectory, backendLaunch.WorkerPid, backendLaunch.WorkerCreatedUtc);
                    if (uncertain != null)
                    {
                        // 进程可能恰在上次读状态后完成，先补读终态，不能把正常收尾误记为待确认。
                        if (connection.Sftp.Exists(sftpRun + "/status.json"))
                        {
                            try
                            {
                                var finalState = JsonSerializer.Deserialize<RemoteState>(connection.Sftp.ReadAllText(sftpRun + "/status.json"), JsonOptions);
                                if (finalState?.State is "Succeeded" or "Failed") continue;
                            }
                            catch (JsonException) { }
                        }
                        result.Pending = true;
                        result.Message = uncertain.Message;
                        log(result.Message);
                        return result;
                    }
                }
            }

            result.Pending = true;
            result.Message = "等待结果超时。远程任务可能仍在执行或已中断，请检查 " + Path.Combine(runDirectory, "status.json") +
                (p.Kind == PublishKind.DotNet ? " 及 " + Path.Combine(runDirectory, "worker-startup") : "") + "，不要据此重复操作。";
        }
        catch (RemoteCommandException ex)
        {
            result.Pending = started && svc.Publish?.Kind == PublishKind.DotNet;
            result.Message = result.Pending
                ? $"服务器启动响应或最终结果尚不能确认，远程{operation}可能已开始，请勿重复操作；请检查 " +
                  Path.Combine(result.RemoteRunDirectory, "status.json") + " 及 " +
                  Path.Combine(result.RemoteRunDirectory, "worker-startup") + "。原因：" + ex.Message
                : $"服务器拒绝{operation}命令：" + ex.Message;
        }
        catch (Exception ex)
        {
            result.Pending = started;
            result.Message = started
                ? $"连接或结果读取中断，远程{operation}结果未知，请勿重复操作；请检查 " + Path.Combine(result.RemoteRunDirectory, "status.json") +
                  (svc.Publish?.Kind == PublishKind.DotNet ? " 及 " + Path.Combine(result.RemoteRunDirectory, "worker-startup") : "") + "。原因：" + ex.Message
                : operation + "未完成：" + ex.Message;
        }
        log(result.Message);
        return result;
    }

    private record PackageFile(string Path, string Hash, long Size);
    // 只在本次新建的 ZIP 内复制 SDK 生成的 apphost；不重命名 DLL，也不修改源目录。
    internal static void PrepareNamedExecutable(string packagePath, RemotePublishSettings settings)
    {
        if (!IsValidProcessName(settings.ProcessName)) throw new InvalidOperationException("进程名称无效。");
        var originalPath = Path.ChangeExtension(settings.DllPath, ".exe").Replace('\\', '/');
        var namedPath = ExecutableRelativePath(settings).Replace('\\', '/');
        using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update);
        var original = archive.Entries.SingleOrDefault(entry => entry.FullName.Equals(originalPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("发布包缺少对应的 EXE 启动文件：" + originalPath + "。请启用源码构建，或提供含 UseAppHost=true 产物的目录。");
        if (original.Length > 32 * 1024 * 1024) throw new InvalidOperationException("命名进程需使用与 DLL 配套的普通 apphost，不支持该大型 EXE。");
        using var content = new MemoryStream();
        using (var input = original.Open()) input.CopyTo(content);
        var bytes = content.ToArray();
        var binding = Encoding.UTF8.GetBytes(Path.GetFileName(settings.DllPath) + "\0");
        if (bytes.Length < 64 || bytes[0] != 'M' || bytes[1] != 'Z' || bytes.AsSpan().IndexOf(binding) < 0)
            throw new InvalidOperationException("EXE 不是绑定目标 DLL 的 Windows apphost：" + originalPath);
        var existing = archive.Entries.SingleOrDefault(entry => entry.FullName.Equals(namedPath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            using var input = existing.Open();
            if (!SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                throw new InvalidOperationException("进程名称与包内其他 EXE 冲突：" + namedPath);
            return;
        }
        using var output = archive.CreateEntry(namedPath, CompressionLevel.Optimal).Open();
        output.Write(bytes);
    }

    private class RemoteState
    {
        public string State { get; set; } = "Running";
        public string Message { get; set; } = "";
        public string[] Lines { get; set; } = Array.Empty<string>();
        public int ApplicationPid { get; set; }
        public string ApplicationCreatedUtc { get; set; } = "";
        public string ApplicationExecutablePath { get; set; } = "";
    }

    private static string DecodeValue(string variable, string value)
        => "$" + variable + " = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
           Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "'))\n";

    private static void UploadText(SftpClient client, string path, string text, bool withBom = false)
    {
        var encoding = new UTF8Encoding(withBom);
        using var stream = new MemoryStream(encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray());
        client.UploadFile(stream, path, false);
    }

    private static string BuildWorkerLaunchScript(PublishKind kind, string runDirectory)
    {
        var values = DecodeValue("workerFile", Path.Combine(runDirectory, "deploy.ps1"));
        // 静态文件没有驻留进程；直接在 SSH 会话内运行脚本，不要求 WMI 权限。
        if (kind == PublishKind.StaticFiles) return values + "& $workerFile\n";
        var script = DecodeValue("launcherFile", Path.Combine(runDirectory, "launch-worker.ps1")) + "& $launcherFile\n";
        if (BuildPowerShellCommand(script).Length > 8000)
            throw new InvalidOperationException("远程启动路径过长，未发送执行请求。");
        return script;
    }

    private sealed class BackendWorkerLaunch
    {
        public string State { get; set; } = "Pending";
        public string RunDirectory { get; set; } = "";
        public string LogDirectory { get; set; } = "";
        public int WorkerPid { get; set; }
        public string WorkerCreatedUtc { get; set; } = "";
        public bool CommitAttempted { get; set; }
        public string Message { get; set; } = "";
    }

    private static BackendWorkerLaunch ParseBackendWorkerLaunch(string output, string runDirectory)
    {
        var logDirectory = Path.Combine(runDirectory, "worker-startup");
        var unknown = new BackendWorkerLaunch { RunDirectory = runDirectory, LogDirectory = logDirectory,
            Message = "后端启动回执尚不能确认，未重新发送发布请求；请核对原 status.json 和启动日志：" + logDirectory };
        if (string.IsNullOrWhiteSpace(output)) return unknown;
        try
        {
            using var document = JsonDocument.Parse(output);
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object ||
                !value.TryGetProperty("CommitAttempted", out var commit) || commit.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !value.TryGetProperty("WorkerPid", out var pid) || pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out _) ||
                !value.TryGetProperty("WorkerCreatedUtc", out var created) || created.ValueKind != JsonValueKind.String) return unknown;
            var launch = JsonSerializer.Deserialize<BackendWorkerLaunch>(output, JsonOptions);
            if (launch == null || !string.Equals(launch.RunDirectory, runDirectory, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(launch.LogDirectory, logDirectory, StringComparison.OrdinalIgnoreCase)) return unknown;
            if (launch.State == "Committed" && launch.CommitAttempted && launch.WorkerPid > 0 &&
                DateTimeOffset.TryParse(launch.WorkerCreatedUtc, out _)) return launch;
            if (launch.State == "Failed" && !launch.CommitAttempted && launch.WorkerPid == 0 &&
                string.IsNullOrEmpty(launch.WorkerCreatedUtc) && !string.IsNullOrWhiteSpace(launch.Message)) return launch;
            if (!string.IsNullOrWhiteSpace(launch.Message)) unknown.Message += "。原因：" + launch.Message;
        }
        catch (JsonException) { }
        return unknown;
    }

    private static string BuildBackendWorkerProbeScript(string runDirectory, int workerPid, string workerCreatedUtc)
        => DecodeValue("runDirectory", runDirectory) + DecodeValue("workerCreated", workerCreatedUtc) +
           "$workerId=" + workerPid + "\n" + """
$state='Unknown'
try {
    $worker=[Diagnostics.Process]::GetProcessById($workerId)
    if ($worker.HasExited -or $worker.StartTime.ToUniversalTime().ToString('o') -cne $workerCreated) { $state='Exited' }
    else { $state='Running' }
} catch [ArgumentException] { $state='Exited' }
catch { $state='Unknown' }
@{State=$state;RunDirectory=$runDirectory;WorkerPid=$workerId;WorkerCreatedUtc=$workerCreated}|ConvertTo-Json -Compress
""";

    private static RemotePublishResult? ParseBackendWorkerProbe(string output, string runDirectory, int workerPid, string workerCreatedUtc)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            var value = document.RootElement;
            if (value.GetProperty("State").GetString() == "Running" &&
                string.Equals(value.GetProperty("RunDirectory").GetString(), runDirectory, StringComparison.OrdinalIgnoreCase) &&
                value.GetProperty("WorkerPid").GetInt32() == workerPid &&
                value.GetProperty("WorkerCreatedUtc").GetString() == workerCreatedUtc) return null;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        return new RemotePublishResult { Pending = true, RemoteRunDirectory = runDirectory,
            Message = "原后端发布进程已退出或身份尚不能确认，尚无可确认的最终状态；未重新发布。请核对原 status.json 和启动日志：" +
                Path.Combine(runDirectory, "worker-startup") };
    }

    private static string BuildBackendWorkerLaunchScript(string runDirectory)
    {
        // 原生启动器保持与业务子进程相同的句柄隔离和 Prepare/Commit 语义。
        var definition = RemoteProcessLogging.Script[..RemoteProcessLogging.Script.IndexOf("function Start-CapturedProcess(", StringComparison.Ordinal)];
        return PathHelpers + definition + DecodeValue("runDirectory", runDirectory) + """
Assert-SafeTree $runDirectory
$workerFile=Join-Path $runDirectory 'deploy.ps1'
$logDirectory=Join-Path $runDirectory 'worker-startup'
Assert-SafeTree $workerFile
Assert-SafeTree $logDirectory
if (!(Test-Path -LiteralPath $workerFile -PathType Leaf)) { throw '发布工作脚本不存在。' }
if (Test-Path -LiteralPath $logDirectory) { throw '原启动目录已存在，未再次启动。' }
[void][IO.Directory]::CreateDirectory($logDirectory)
function Save-StartupRecord([string]$name, $value) {
    $bytes=[Text.UTF8Encoding]::new($false).GetBytes(($value|ConvertTo-Json -Depth 5 -Compress))
    $stream=[IO.File]::Open((Join-Path $logDirectory $name),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
Save-StartupRecord 'claim.json' @{RequestedUtc=[DateTime]::UtcNow.ToString('o')}
$launch=$null
$commitAttempted=$false
$workerId=0
$workerCreated=''
$stage='Initialize'
try {
    Initialize-CapturedLaunch
    $powershell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $command='"'+$powershell+'" -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$workerFile+'"'
    $stage='Prepare'
    $launch=[AdsLauncher.CapturedLaunch]::Prepare($powershell,$command,$runDirectory,$logDirectory)
    $workerId=$launch.ProcessId
    $stage='Identity'
    $worker=[Diagnostics.Process]::GetProcessById($workerId)
    if ($worker.HasExited) { throw '新发布进程在放行前已退出。' }
    $workerCreated=$worker.StartTime.ToUniversalTime().ToString('o')
    $identity=[ordered]@{State='Prepared';RunDirectory=$runDirectory;LogDirectory=$logDirectory;WorkerPid=$workerId;WorkerCreatedUtc=$workerCreated;CommitAttempted=$false;CommandLine=$command;PreparedUtc=[DateTime]::UtcNow.ToString('o')}
    $stage='PersistIdentity'
    Save-StartupRecord 'worker.json' $identity
    $stage='Commit'
    $commitAttempted=$true
    $launch.Commit()
    $identity.State='Committed'
    $identity.CommitAttempted=$true
    $identity['CommittedUtc']=[DateTime]::UtcNow.ToString('o')
    $stage='PersistCommitted'
    Save-StartupRecord 'committed.json' $identity
    $identity|ConvertTo-Json -Depth 5 -Compress
} catch {
    $cursor=$_.Exception
    $nativeCode=$null
    $last=$cursor
    while ($null -ne $cursor) { $last=$cursor; if ($cursor -is [ComponentModel.Win32Exception]) { $nativeCode=$cursor.NativeErrorCode }; $cursor=$cursor.InnerException }
    # 有子进程或已尝试放行时只记录待确认，不能将已开始的发布写成可重试失败。
    $state=if ($null -eq $launch -and !$commitAttempted) { 'Failed' } else { 'Pending' }
    $failure=[ordered]@{State=$state;RunDirectory=$runDirectory;LogDirectory=$logDirectory;WorkerPid=$workerId;WorkerCreatedUtc=$workerCreated;CommitAttempted=$commitAttempted;Stage=$stage;Message=('后端原生启动异常：'+$last.Message+'；启动日志：'+$logDirectory);NativeErrorCode=$nativeCode;HResult=$last.HResult;ObservedUtc=[DateTime]::UtcNow.ToString('o')}
    Save-StartupRecord 'error.json' $failure
    $failure|ConvertTo-Json -Depth 5 -Compress
} finally { if ($null -ne $launch) { $launch.Dispose() } }
""";
    }

    private static string BuildPowerShellCommand(string script)
    {
        var wrapped = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
                      "[Console]::OutputEncoding=[Text.Encoding]::UTF8; try {\n" +
                      script + "\n} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        return "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped));
    }

    private static SshCommand CreatePowerShellCommand(SshClient client, string script, TimeSpan timeout)
    {
        var command = client.CreateCommand(BuildPowerShellCommand(script));
        command.CommandTimeout = timeout;
        return command;
    }

    private static string RunPowerShell(SshClient client, string script)
    {
        using var command = CreatePowerShellCommand(client, script, TimeSpan.FromMinutes(2));
        var output = command.Execute();
        CheckPowerShellExit(command);
        return output.TrimStart('\uFEFF');
    }

    private static void CheckPowerShellExit(SshCommand command)
    {
        if (command.ExitStatus is not int exitCode) throw new IOException("SSH 未返回命令退出码，执行结果无法确认。");
        if (exitCode != 0) throw new RemoteCommandException(FormatPowerShellError(command.Error, exitCode));
    }

    /// <summary>SSH 的 stderr 可能混合文本与 CLIXML；只显示错误流，排除模块加载进度。</summary>
    private static string FormatPowerShellError(string error, int exitCode)
    {
        var text = error.TrimStart('\uFEFF').Replace("#< CLIXML", "");
        text = Regex.Replace(text, @"<Objs\b[^>]*>.*?</Objs>", match =>
        {
            try
            {
                using var reader = XmlReader.Create(new StringReader(match.Value), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
                });
                var document = XDocument.Load(reader);
                var errors = document.Root!.Elements().Where(e =>
                    string.Equals((string?)e.Attribute("S"), "error", StringComparison.OrdinalIgnoreCase));
                return string.Join(Environment.NewLine, errors.Select(e =>
                    XmlConvert.DecodeName(e.Name.LocalName == "S" ? e.Value :
                        e.Descendants().FirstOrDefault(x => x.Name.LocalName == "ToString")?.Value ?? "PowerShell 返回错误。")));
            }
            catch (XmlException) { return "PowerShell 错误详情无法解析。"; }
        }, RegexOptions.Singleline);
        text = text.Trim();
        return string.IsNullOrWhiteSpace(text) ? $"远程命令失败，退出码：{exitCode}（服务器未返回可读错误）。" : text;
    }


    private sealed class RemoteCommandException(string message) : InvalidOperationException(message);

    private static RemoteConnection ConnectForPublish(RemotePublishSettings p, Func<string, bool> trustHost, Action<string> log)
        => SshStartupRetry.Connect(() => new RemoteConnection(p, trustHost), connection => connection.Connect(), log);

    internal sealed class RemoteConnection : IDisposable
    {
        private readonly PrivateKeyFile? _key;
        public SshClient Ssh { get; }
        public SftpClient Sftp { get; }

        public RemoteConnection(RemotePublishSettings p, Func<string, bool> trustHost)
        {
            var secret = UnprotectSecret(p.ProtectedSecret);
            AuthenticationMethod authentication;
            if (p.Authentication == SshAuthenticationKind.PrivateKey)
            {
                _key = string.IsNullOrEmpty(secret) ? new PrivateKeyFile(p.PrivateKeyPath) : new PrivateKeyFile(p.PrivateKeyPath, secret);
                authentication = new PrivateKeyAuthenticationMethod(p.Username, _key);
            }
            else authentication = new PasswordAuthenticationMethod(p.Username, secret);
            var info = new ConnectionInfo(p.Host, p.Port, p.Username, authentication) { Timeout = TimeSpan.FromSeconds(20) };
            Ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(15) };
            Sftp = new SftpClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(15), OperationTimeout = TimeSpan.FromMinutes(2) };
            foreach (var client in new BaseClient[] { Ssh, Sftp })
            {
                client.HostKeyReceived += (_, e) =>
                {
                    var fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
                    if (string.IsNullOrWhiteSpace(p.HostKeyFingerprint) && trustHost(fingerprint))
                        p.HostKeyFingerprint = fingerprint;
                    e.CanTrust = string.Equals((p.HostKeyFingerprint ?? "").Trim().TrimEnd('='), fingerprint, StringComparison.Ordinal);
                };
            }
        }

        public void Connect() { Ssh.Connect(); Sftp.Connect(); }
        public void Dispose() { Sftp.Dispose(); Ssh.Dispose(); _key?.Dispose(); }
    }

    private const string PathHelpers = """
function Assert-SafeTree([string]$path) {
    if ($path -notmatch '^[A-Za-z]:[\\/]') { throw '仅支持 Windows 本地磁盘绝对路径。' }
    $cursor = [IO.Path]::GetFullPath($path)
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ('目录或文件不能是符号链接/联接点：' + $cursor)
            }
        }
        $next = [IO.Path]::GetDirectoryName($cursor)
        if ($next -eq $cursor) { break }
        $cursor = $next
    }
}

function Resolve-PackagePath([string]$root, [string]$relative) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative.Contains(':')) {
        throw ('非法包路径：' + $relative)
    }
    foreach ($part in $relative.Replace('\','/').Split('/')) {
        if (!$part -or $part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
            $part -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') {
            throw ('非法包路径：' + $relative)
        }
    }
    $rootFull = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath([IO.Path]::Combine($rootFull, $relative.Replace('/','\')))
    if (!$full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw '包文件越出目标目录。' }
    Assert-SafeTree $full
    return $full
}

""";

    private const string WorkerScript = """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version 2
$runDirectory = $PSScriptRoot
$statusPath = Join-Path $runDirectory 'status.json'
$lines = New-Object 'System.Collections.Generic.List[string]'
$lockHandle = $null
$originals = New-Object 'System.Collections.Generic.List[object]'
$applied = New-Object 'System.Collections.Generic.List[object]'
$oldProcesses = @()
$newProcess = $null
$stopAttempted = $false
$updatesStarted = $false
$request = $null
$restartOnly = $false
$stopOnly = $false
$deploymentSucceeded = $false
$finishedUtc = ''
$recoveryState = 'NotNeeded'

function Save-State([string]$state, [string]$message) {
    $data = @{ State = $state; Message = $message; Lines = @($script:lines.ToArray()); WorkerPid = $PID; ApplicationPid = $(if ($null -ne $script:newProcess) { [int]$script:newProcess.ProcessId } else { 0 }); ApplicationCreatedUtc = $(if ($null -ne $script:newProcess) { $script:newProcess.CreationDate.ToUniversalTime().ToString('o') } else { '' }); UpdatedUtc = [DateTime]::UtcNow.ToString('o'); FinishedUtc = $script:finishedUtc; RecoveryState = $script:recoveryState }
    $data.ApplicationExecutablePath = if ($null -ne $script:newProcess) { [string]$script:newProcess.ExecutablePath } else { '' }
    [IO.File]::WriteAllText($script:statusPath, (ConvertTo-Json -InputObject $data -Depth 8), [Text.UTF8Encoding]::new($false))
}
function Report([string]$message) {
    $script:lines.Add((Get-Date -Format 'HH:mm:ss') + ' ' + $message)
    Save-State 'Running' $message
}
function Get-Sha256([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') }
    finally { $algorithm.Dispose(); $stream.Dispose() }
}
function Copy-Checked([string]$source, [string]$destination, [string]$expectedHash) {
    Assert-SafeTree $source
    Assert-SafeTree $destination
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination -Force
    if ((Get-Sha256 $destination) -ne $expectedHash) {
        throw ('复制后的文件校验失败：' + $destination)
    }
}
function Get-ProcessRecord([int]$processId) {
    return Get-CimInstance Win32_Process -Filter ("ProcessId=" + $processId)
}
function Is-SameProcess($actual, $expected) {
    # 暂挂启动期间 WMI 可能尚未填入路径和命令行；创建时间用于存活与 PID 复用判断。
    return $null -ne $actual -and $actual.CreationDate.ToUniversalTime().ToString('o') -eq $expected.CreationDate.ToUniversalTime().ToString('o')
}
function Stop-ExactProcesses([object[]]$processes) {
    foreach ($candidate in $processes) {
        $current = Get-ProcessRecord ([int]$candidate.ProcessId)
        if ($null -eq $current) { continue }
        if (!(Is-SameProcess $current $candidate)) { throw '目标 PID 已被复用，已拒绝停止。' }
        if (($candidate.ExecutablePath -and $current.ExecutablePath -ine $candidate.ExecutablePath) -or
            ($candidate.CommandLine -and $current.CommandLine -cne $candidate.CommandLine)) { throw '目标进程路径或命令行发生变化，已拒绝停止。' }
        $stopped = Invoke-CimMethod -InputObject $current -MethodName Terminate -Arguments @{ Reason = [uint32]0 }
        if ($stopped.ReturnValue -ne 0) { throw ('停止 PID ' + $current.ProcessId + ' 失败，返回码：' + $stopped.ReturnValue) }
        $limit = [DateTime]::UtcNow.AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 250
            $alive = Get-ProcessRecord ([int]$candidate.ProcessId)
        } while ((Is-SameProcess $alive $candidate) -and [DateTime]::UtcNow -lt $limit)
        if (Is-SameProcess $alive $candidate) { throw ('目标程序停止超时，PID：' + $candidate.ProcessId) }
    }
}
function New-DetachedProcess([string]$command, [string]$directory) {
    return Start-CapturedProcess $command $directory
}
# 日志接入失败时，恢复旧程序仍保留原有 WMI 启动途径。
function Start-LegacyDetachedProcess([string]$command, [string]$directory) {
    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{
        ShowWindow = [uint16]0; CreateFlags = [uint32]0x01000000
    }
    $created = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine = $command; CurrentDirectory = $directory; ProcessStartupInformation = $startup
    }
    if ($created.ReturnValue -ne 0) { throw ('恢复后台进程失败，WMI 返回码：' + $created.ReturnValue) }
    $record = Get-ProcessRecord ([int]$created.ProcessId)
    if ($null -eq $record) { throw '旧程序恢复启动后立即退出，请检查程序日志。' }
    return $record
}
function Check-Started($record, [string]$healthUrl, [int]$stableSeconds = 10) {
    $startedAt = [DateTime]::UtcNow
    $deadline = $startedAt.AddSeconds(60)
    do {
        Start-Sleep -Seconds 1
        if (!(Is-SameProcess (Get-ProcessRecord ([int]$record.ProcessId)) $record)) {
            throw ('程序启动后退出，PID：' + $record.ProcessId + '；请检查程序日志。')
        }
        if (([DateTime]::UtcNow - $startedAt).TotalSeconds -lt $stableSeconds) { continue }
        if ([string]::IsNullOrWhiteSpace($healthUrl)) { return }
        try {
            $response = Invoke-WebRequest -Uri $healthUrl -UseBasicParsing -TimeoutSec 4
            if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 300) { return }
        } catch { }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw '程序已启动，但健康检查在 60 秒内未通过。'
}
function Find-Targets([bool]$requireSelection) {
    $absolute = New-Object 'System.Collections.Generic.List[object]'
    $relative = New-Object 'System.Collections.Generic.List[object]'
    foreach ($proc in @(Get-CimInstance Win32_Process -Filter "Name LIKE '%.exe'")) {
        if ($proc.Name -ine 'dotnet.exe') {
            $selected = [int]$proc.ProcessId -eq [int]$script:request.InitialProcessId -and
                $proc.CreationDate.ToUniversalTime().ToString('o') -eq [string]$script:request.InitialProcessCreatedUtc -and
                ![string]::IsNullOrEmpty($script:recordedExe)
            if ($proc.Name -ine [IO.Path]::GetFileName($script:exeFull) -and
                $proc.Name -ine [IO.Path]::GetFileName($script:defaultExe) -and
                $proc.Name -ine [IO.Path]::GetFileName($script:recordedExe) -and !$selected) { continue }
            if (!$proc.ExecutablePath) { throw '无法读取候选 EXE 完整路径，已拒绝操作。' }
            if (!$selected -and $script:recordedExe -and [string]$proc.ExecutablePath -ieq $script:recordedExe -and
                [string]$proc.ExecutablePath -ine $script:exeFull -and [string]$proc.ExecutablePath -ine $script:defaultExe) {
                throw '原命名 EXE 的进程身份已变化，请重新选择现有进程；未启动或停止程序。'
            }
            if ([string]$proc.ExecutablePath -ieq $script:exeFull -or [string]$proc.ExecutablePath -ieq $script:defaultExe -or
                ($selected -and [string]$proc.ExecutablePath -ieq $script:recordedExe)) { $absolute.Add($proc) }
            continue
        }
        if (!$proc.CommandLine) { throw '无法读取部分 dotnet 进程命令行，请使用有权管理目标进程的 SSH 账号。' }
        $parts = [AdsLauncher.NativeArguments]::Split([string]$proc.CommandLine)
        $index = 1
        if ($parts.Length -gt 1 -and $parts[1] -eq 'exec') { $index = 2 }
        if ($parts.Length -le $index) { continue }
        $dll = $parts[$index]
        if ([IO.Path]::IsPathRooted($dll)) {
            if ([IO.Path]::GetFullPath($dll).Equals($script:dllFull, [StringComparison]::OrdinalIgnoreCase)) { $absolute.Add($proc) }
        } elseif ($dll.Replace('/','\').Equals($script:request.DllPath.Replace('/','\'), [StringComparison]::OrdinalIgnoreCase)) {
            $relative.Add($proc)
        }
    }
    $chosen = @($relative | Where-Object {
        [int]$_.ProcessId -eq [int]$script:request.InitialProcessId -and
        $_.CreationDate.ToUniversalTime().ToString('o') -eq [string]$script:request.InitialProcessCreatedUtc
    })
    if ($requireSelection -and $absolute.Count -eq 0 -and $relative.Count -gt 0 -and $chosen.Count -eq 0) {
        throw ('发现相对 DLL 启动的进程，无法核对工作目录。请在配置中“选择现有进程”后发布。候选 PID：' +
            (($relative | ForEach-Object { $_.ProcessId }) -join ', '))
    }
    return @($absolute.ToArray()) + $chosen
}

try {
    Report '开始检查远程任务；此时尚未停止程序。'
    Assert-SafeTree $runDirectory
    $request = Get-Content -LiteralPath (Join-Path $runDirectory 'request.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $restartOnly = $request.PSObject.Properties.Name -contains 'RestartOnly' -and [bool]$request.RestartOnly
    $stopOnly = $request.PSObject.Properties.Name -contains 'StopOnly' -and [bool]$request.StopOnly
    if (($restartOnly -or $stopOnly) -and !$request.Backend) { throw '只有 .NET 后端支持远端启停。' }
    if ($restartOnly -and $stopOnly) { throw '启停操作类型冲突。' }
    $target = [IO.Path]::GetFullPath([string]$request.RemoteDirectory).TrimEnd('\')
    if ($target -eq [IO.Path]::GetPathRoot($target).TrimEnd('\')) { throw '目标不能是磁盘根目录。' }
    Assert-SafeTree $target
    $stageRoot = [IO.Path]::GetDirectoryName($runDirectory)
    if ($stageRoot -ne [IO.Path]::Combine([IO.Path]::GetDirectoryName($target), '.' + [IO.Path]::GetFileName($target) + '.ads-publish')) {
        throw '临时目录与目标目录不匹配。'
    }
    # 文件句柄锁跨客户端生效，进程退出后自动释放；不删除锁文件或任何历史发布文件。
    try { $lockHandle = [IO.File]::Open((Join-Path $stageRoot 'deploy.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch { throw '该远程目录已有发布任务执行中，请等待完成后重试。' }
    $releaseLease=Join-Path $stageRoot 'release.lock'
    Assert-SafeTree $releaseLease
    if([IO.File]::Exists($releaseLease)) {
        $owner=if($request.PSObject.Properties.Name -contains 'ReleaseId'){[string]$request.ReleaseId}else{''}
        if([IO.File]::ReadAllText($releaseLease) -cne $owner){throw '该服务属于尚未结束的一键发布批次，请先处理原批次。'}
    }
    if (!$restartOnly -and !$stopOnly) {
        $package = Join-Path $runDirectory 'package.zip'
        if ((Get-Sha256 $package) -ne $request.ExpectedPackageHash) { throw '上传包 SHA256 校验失败。' }
        $payload = Join-Path $runDirectory 'payload'
        $backup = Join-Path $runDirectory 'backup'
        [IO.Directory]::CreateDirectory($payload) | Out-Null
        $manifest = @{}
        foreach ($file in @($request.Files)) {
            $relativePath = [string]$file.Path
            Resolve-PackagePath $target $relativePath | Out-Null
            Resolve-PackagePath $payload $relativePath | Out-Null
            if ($manifest.ContainsKey($relativePath)) { throw ('重复的包路径：' + $relativePath) }
            $manifest[$relativePath] = $file
        }
        if ($manifest.Count -eq 0) { throw '发布包为空。' }
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($package)
        try {
            if ($zip.Entries.Count -ne $manifest.Count) { throw '包内容与清单数量不一致。' }
            $seen = @{}
            foreach ($entry in $zip.Entries) {
                $name = $entry.FullName
                if (!$manifest.ContainsKey($name) -or $seen.ContainsKey($name)) { throw ('包包含未声明或重复的路径：' + $name) }
                $seen[$name] = $true
                $output = Resolve-PackagePath $payload $name
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $output, $false)
                if ($entry.Length -ne $manifest[$name].Size -or
                    (Get-Sha256 $output) -ne $manifest[$name].Hash) {
                    throw ('预解压文件校验失败：' + $name)
                }
            }
        } finally { $zip.Dispose() }
        Report ('上传包和 ' + $manifest.Count + ' 个文件校验通过。')
    }

    if ($request.Backend) {
        Import-Module (Join-Path $PSHOME 'Modules\CimCmdlets\CimCmdlets.psd1') -ErrorAction Stop
        $dllFull = Resolve-PackagePath $target ([string]$request.DllPath)
        $processName = if ($request.PSObject.Properties.Name -contains 'ProcessName') { [string]$request.ProcessName } else { '' }
        if ($processName -and ($processName -cnotmatch '^[\p{L}\p{N}_][\p{L}\p{N} ._-]{0,63}$' -or $processName.EndsWith('.') -or $processName.EndsWith(' ') -or $processName.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase) -or $processName -ieq 'dotnet')) {
            throw '进程名称无效。'
        }
        $defaultExe = [IO.Path]::ChangeExtension($dllFull, '.exe')
        $exeRelative = if ($processName) { [IO.Path]::Combine([IO.Path]::GetDirectoryName([string]$request.DllPath), $processName + '.exe') } else { [IO.Path]::ChangeExtension([string]$request.DllPath, '.exe') }
        $exeFull = Resolve-PackagePath $target $exeRelative
        $recordedExe = ''
        if ($request.PSObject.Properties.Name -contains 'InitialExecutablePath' -and ![string]::IsNullOrEmpty([string]$request.InitialExecutablePath)) {
            $previous = [string]$request.InitialExecutablePath
            if ([IO.Path]::IsPathRooted($previous) -and [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($previous)) -ieq [IO.Path]::GetDirectoryName($dllFull) -and [IO.Path]::GetExtension($previous) -ieq '.exe') {
                $recordedExe = [IO.Path]::GetFullPath($previous)
            }
        }
        if ($restartOnly) {
            if (!(Test-Path -LiteralPath $dllFull -PathType Leaf)) { throw '服务器目标 DLL 不存在，未停止程序。' }
        } elseif (!$stopOnly -and !$manifest.ContainsKey(([string]$request.DllPath).Replace('\','/'))) { throw '清单中缺少目标 DLL。' }
        # 采用 Windows 原生命令行解析，避免把参数中的相似 DLL 或相同 PID 当作目标。
        $nativeCode = 'using System; using System.Runtime.InteropServices; namespace AdsLauncher {
            public static class NativeArguments {
                [DllImport("shell32.dll", SetLastError=true)] static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string text, out int count);
                [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr address);
                public static string[] Split(string text) {
                    int count; var pointer = CommandLineToArgvW(text, out count);
                    if (pointer == IntPtr.Zero) throw new InvalidOperationException("命令行解析失败");
                    try { var values = new string[count]; for(int i=0;i<count;i++) values[i]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer,i*IntPtr.Size)); return values; }
                    finally { LocalFree(pointer); }
                }
            }
        }'
        Add-Type -TypeDefinition $nativeCode
        $oldProcesses = @(Find-Targets $true)
        if (($restartOnly -or $stopOnly) -and $oldProcesses.Count -gt 1) { throw ('发现多个匹配实例，无法直接启停，当前匹配 ' + $oldProcesses.Count + ' 个；请先核对服务器进程。') }
        $launchExe = if ($processName) { $exeFull } else { '' }
        $automaticName = $request.PSObject.Properties.Name -contains 'AutomaticProcessName' -and [bool]$request.AutomaticProcessName
        if ($restartOnly -and $automaticName) {
            # 自动改名仅在发布生效；重启沿用实际实例或已确认路径，不切换到尚未发布的新名称。
            if ($oldProcesses.Count -eq 1) {
                $launchExe = if ($oldProcesses[0].Name -ieq 'dotnet.exe') { '' } else { [string]$oldProcesses[0].ExecutablePath }
            } elseif ($recordedExe) { $launchExe = $recordedExe }
            elseif (($request.PSObject.Properties.Name -contains 'InitialExecutablePath' -and [IO.Path]::GetFileName([string]$request.InitialExecutablePath) -ieq 'dotnet.exe') -or !(Test-Path -LiteralPath $exeFull -PathType Leaf)) { $launchExe = '' }
        }
        if (!$stopOnly) {
            if ($launchExe) {
                if ($restartOnly) {
                    Assert-SafeTree $launchExe
                    if (!(Test-Path -LiteralPath $launchExe -PathType Leaf)) { throw '服务器命名 EXE 不存在，请先发布命名版本；未停止程序。' }
                } elseif (!$manifest.ContainsKey($exeRelative.Replace('\','/'))) { throw '清单中缺少命名 EXE。' }
            } else {
                $dotnet = (Get-Command -Name ([string]$request.DotNetPath) -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
                if ([IO.Path]::GetFileName($dotnet) -ne 'dotnet.exe') { throw '启动程序必须是 dotnet.exe。' }
            }
        }
        foreach ($old in $oldProcesses) {
            $ownerService = @(Get-CimInstance Win32_Service -Filter ("ProcessId=" + $old.ProcessId))
            if ($ownerService.Count -gt 0) { throw '目标由 Windows 服务托管；当前发布模式适用于独立 dotnet 程序，已中止且未停止服务。' }
        }
        if ($stopOnly) {
            $stopAttempted = $oldProcesses.Count -gt 0
            Report ('正在停止指定服务，匹配实例：' + $oldProcesses.Count)
            Stop-ExactProcesses $oldProcesses
            # 观察短时间内的自动拉起；停止失败不会进入重启/发布的恢复启动路径。
            $deadline = [DateTime]::UtcNow.AddSeconds(2)
            do {
                if (@(Find-Targets $true).Count -gt 0) { throw '停止后仍有目标实例，可能被其他程序自动拉起；请核查服务器。' }
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $deadline)
            $completed = if ($oldProcesses.Count -eq 0) { '目标服务已处于停止状态。' } else { '目标服务已停止，不会自动重新启动。' }
            Report $completed
            $finishedUtc = [DateTime]::UtcNow.ToString('o')
            Save-State 'Succeeded' ($completed + ' 执行记录：' + $runDirectory)
            return
        }
        # 先确认两个操作所需的 WMI 类存在；实际调用失败仍会中止或回滚。
        Get-CimClass Win32_ProcessStartup | Out-Null
        Initialize-CapturedLaunch
        if ($restartOnly -and $oldProcesses.Count -eq 0) {
            Report '目标程序未运行，将使用服务器现有文件直接启动并保存运行记录。'
        } else {
            $stopAttempted = $true
            Report ('停止指定 .NET 程序，匹配实例：' + $oldProcesses.Count)
            Stop-ExactProcesses $oldProcesses
        }
        if (@(Find-Targets $false).Count -gt 0) { throw '停止后仍有目标实例运行，可能存在自动拉起程序，已中止更新。' }
    }

    if (!$restartOnly) {
        Report ('正在备份将被覆盖的文件：' + $backup)
        foreach ($file in @($request.Files)) {
            $destination = Resolve-PackagePath $target ([string]$file.Path)
            $backupFile = Resolve-PackagePath $backup ([string]$file.Path)
            $exists = Test-Path -LiteralPath $destination
            if ($exists -and !(Test-Path -LiteralPath $destination -PathType Leaf)) { throw ('目标路径被目录占用：' + $file.Path) }
            $oldHash = ''
            if ($exists) {
                $oldHash = (Get-Sha256 $destination)
                Copy-Checked $destination $backupFile $oldHash
            }
            $originals.Add([pscustomobject]@{ Path=$file.Path; Exists=$exists; Hash=$oldHash })
        }
        [IO.File]::WriteAllText((Join-Path $runDirectory 'backup-manifest.json'),
            (ConvertTo-Json -InputObject @($originals.ToArray()) -Depth 6), [Text.UTF8Encoding]::new($false))
        Report '备份校验完成，正在更新目标目录。'
        $updatesStarted = $true
        # 前端入口放在资源之后替换，旧哈希资源保留，避免入口提前引用尚未上传的文件。
        $ordered = @($request.Files | Sort-Object @{Expression={ if ([IO.Path]::GetFileName($_.Path) -ieq 'index.html') {1} else {0} }}, Path)
        foreach ($file in $ordered) {
            $applied.Add($file)
            Copy-Checked (Resolve-PackagePath $payload ([string]$file.Path)) (Resolve-PackagePath $target ([string]$file.Path)) ([string]$file.Hash)
        }
    }
    if ($request.Backend) {
        if (@(Find-Targets $false).Count -gt 0) { throw '更新期间出现了目标实例，已拒绝重复启动。' }
        Report '正在后台启动 .NET 程序。'
        $command = if ($launchExe) { '"' + $launchExe + '" ' + [string]$request.Arguments } else { '"' + $dotnet + '" "' + $dllFull + '" ' + [string]$request.Arguments }
        $newProcess = New-DetachedProcess $command $target
        Check-Started $newProcess ([string]$request.HealthCheckUrl)
        # 就绪后再次读取完整路径，供下次更换进程名时识别原实例。
        $readyProcess = Get-ProcessRecord ([int]$newProcess.ProcessId)
        if (!(Is-SameProcess $readyProcess $newProcess)) { throw '启动后的进程身份发生变化。' }
        $newProcess = $readyProcess
        if ([string]::IsNullOrWhiteSpace($request.HealthCheckUrl)) {
            Report ('进程已持续运行 10 秒，PID：' + $newProcess.ProcessId + '（未配置 HTTP 健康检查）。')
        } else { Report ('进程与 HTTP 健康检查通过，PID：' + $newProcess.ProcessId) }
    }
    $completed = '发布完成。旧文件备份、发布包和执行记录保留在：' + $runDirectory
    if ($restartOnly) {
        if ($oldProcesses.Count -eq 0) { $completed = '远端 .NET 启动完成，执行记录保留在：' + $runDirectory }
        else { $completed = '远端 .NET 重启完成，执行记录保留在：' + $runDirectory }
    }
    if ($request.Backend) { $completed += ' 日志清理子任务结果：' + (Join-Path $runDirectory 'cleanup-status.json') }
    Report $completed
    $finishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-State 'Succeeded' $completed
    $deploymentSucceeded = $true
} catch {
    $failure = $_.Exception.Message
    $recovery = '未修改目标文件。'
    try {
        if ($null -ne $newProcess) { Stop-ExactProcesses @($newProcess) }
        if ($updatesStarted) {
            if ($request.Backend -and @(Find-Targets $false).Count -gt 0) { throw '仍有目标进程运行，无法安全恢复文件。' }
            Report '更新未成功，正在恢复旧文件；新文件移入 failed-files 保留。'
            $originalMap = @{}
            foreach ($item in $originals) { $originalMap[[string]$item.Path] = $item }
            $restoreErrors = New-Object 'System.Collections.Generic.List[string]'
            for ($i = $applied.Count - 1; $i -ge 0; $i--) {
                $relativePath = [string]$applied[$i].Path
                try {
                    $destination = Resolve-PackagePath $target $relativePath
                    $original = $originalMap[$relativePath]
                    # 写入失败但原文件未改变时无需移动；文件被占用也不妨碍恢复其他已更新文件。
                    if ($original.Exists -and (Test-Path -LiteralPath $destination -PathType Leaf) -and
                        (Get-Sha256 $destination) -eq $original.Hash) { continue }
                    $failedFile = Resolve-PackagePath (Join-Path $runDirectory 'failed-files') $relativePath
                    if (Test-Path -LiteralPath $destination) {
                        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($failedFile)) | Out-Null
                        Move-Item -LiteralPath $destination -Destination $failedFile
                    }
                    if ($original.Exists) {
                        Copy-Checked (Resolve-PackagePath $backup $relativePath) $destination ([string]$original.Hash)
                    }
                } catch { $restoreErrors.Add($relativePath + '：' + $_.Exception.Message) }
            }
            if ($restoreErrors.Count -gt 0) { throw ($restoreErrors -join '；') }
            $recovery = '已恢复旧文件，新文件与备份均已保留。'
        }
        if (!$stopOnly -and $stopAttempted -and $oldProcesses.Count -gt 0) {
            # 仅恢复本次实际停止的实例，仍然存活的实例不重复启动。
            $restoredProcesses = New-Object 'System.Collections.Generic.List[object]'
            foreach ($old in $oldProcesses) {
                if (Is-SameProcess (Get-ProcessRecord ([int]$old.ProcessId)) $old) { continue }
                foreach ($running in @(Find-Targets $false)) {
                    $known = @($oldProcesses) + @($restoredProcesses.ToArray())
                    if (@($known | Where-Object { $_.ProcessId -eq $running.ProcessId -and (Is-SameProcess $running $_) }).Count -eq 0) {
                        throw '发现其他目标实例，未重复启动旧程序，请检查远程进程。'
                    }
                }
                try { $restarted = New-DetachedProcess ([string]$old.CommandLine) $target }
                catch {
                    Report ('恢复时日志接入失败，尝试原有 WMI 启动方式；该恢复实例不捕获控制台输出。原因：' + $_.Exception.Message)
                    $restarted = Start-LegacyDetachedProcess ([string]$old.CommandLine) $target
                }
                Check-Started $restarted '' 5
                $restoredProcesses.Add($restarted)
            }
            $recovery += ' 已恢复原先运行的程序。'
        }
        $recoveryState = if ($updatesStarted -or $stopAttempted) { 'Completed' } else { 'NotNeeded' }
    } catch { $recoveryState = 'Incomplete'; $recovery = '自动恢复未全部完成：' + $_.Exception.Message + '。请检查备份目录和进程状态。' }
    $message = '发布失败：' + $failure + '；' + $recovery + ' 记录目录：' + $runDirectory
    if ($restartOnly) { $message = '远端 .NET 重启失败：' + $failure + '；' + $recovery + ' 记录目录：' + $runDirectory }
    if ($stopOnly) {
        $recoveryState = if ($stopAttempted) { 'Incomplete' } else { 'NotNeeded' }
        $message = '远端服务停止未完成：' + $failure + '；未自动启动任何程序。请核查当前进程。记录目录：' + $runDirectory
    }
    $lines.Add($message)
    $finishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-State 'Failed' $message
} finally {
    if ($null -ne $lockHandle) { $lockHandle.Dispose() }
}

""";
}
