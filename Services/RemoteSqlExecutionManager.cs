using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;
using Renci.SshNet;

namespace AdsAutomationLauncher.Services;

public sealed class RemoteSqlExecutionFileResult
{
    public string RelativePath { get; set; } = "";
    public string State { get; set; } = "NotStarted";
    public string Message { get; set; } = "";
    public int? ExitCode { get; set; }
}

public sealed class RemoteSqlExecutionResult
{
    public bool Success { get; set; }
    public bool Pending { get; set; }
    public string Message { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string RemoteRunDirectory { get; set; } = "";
    public string State { get; set; } = "";
    public string ErrorCode { get; set; } = "";
    public string ConfigurationHash { get; set; } = "";
    public string HostKeyFingerprint { get; set; } = "";
    public List<RemoteSqlExecutionFileResult> Files { get; set; } = new();
}

public sealed class RemoteSqlExecutionFileHash
{
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Length { get; set; }
}

/// <summary>重开窗口后查询同一请求的元数据，不包含 SFTP 认证信息或数据库连接内容。</summary>
public sealed class RemoteSqlExecutionTicket
{
    public string RequestId { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string HostKeyFingerprint { get; set; } = "";
    public string RemoteDirectory { get; set; } = "";
    public string SftpParentDirectory { get; set; } = "";
    public string ConfigurationPath { get; set; } = "";
    public string ConfigurationHash { get; set; } = "";
    public string RemoteRunDirectory { get; set; } = "";
    public string ExecutionDirectory { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string State { get; set; } = "Pending";
    public List<RemoteSqlExecutionFileHash> OrderedFiles { get; set; } = new();
    public List<RemoteSqlExecutionFileResult> Files { get; set; } = new();
}

/// <summary>
/// 上传无凭据的请求，通过服务器独立配置运行 SQL。发送前持久化请求，发送后的不确定结果
/// 只查询原请求，不自动重发；服务器消息和标准错误均不原样展示。
/// </summary>
public static class RemoteSqlExecutionManager
{
    private const int MaxJsonBytes = 4 * 1024 * 1024;
    private static readonly HashSet<string> ErrorCodes = new(StringComparer.Ordinal)
    {
        "InvalidRequest", "UnsafePath", "ConfigurationProtected", "ConfigurationUnreadable", "ConfigurationInvalid",
        "ConfigurationChanged", "ConnectionOptionsUnsupported", "DatabaseRequired", "SqlCmdUnavailable", "SqlCmdUnsupported",
        "EncryptionUnsupported", "ConnectionFailed", "SourceMismatch", "EncodingInvalid", "SqlCmdDirectiveUnsupported",
        "ConfigurationBusy", "PreviousExecutionPending", "StateUnavailable", "ProcessStillRunning", "ProcessIdentityUnknown",
        "ExecutionTimedOut", "SqlFailed", "Unexpected", "Ready", "Running", "Succeeded", "Failed", "Pending", "Acknowledged"
    };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions RecordOptions = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed class StoredRecord
    {
        public int Version { get; set; } = 1;
        public long Sequence { get; set; }
        public RemoteSqlExecutionTicket Ticket { get; set; } = new();
        public RemoteSqlExecutionResult Result { get; set; } = new();
    }
    private sealed record PreparedHelper(string WindowsDirectory, string SftpDirectory, string RunnerHash, string RequestHash);

    public static string DefaultWorkDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AdsAutomationLauncher", "ScriptUpdates");

    /// <summary>读取待确认请求；损坏或不完整记录会报错，不能当作没有待确认任务。</summary>
    public static List<RemoteSqlExecutionTicket> LoadPending(string workDirectory)
    {
        var root = StoreRoot(workDirectory);
        using var gate = OpenStoreLock(root);
        return ReadLatestRecords(root).Where(record => record.Result.Pending)
            .OrderByDescending(record => record.Ticket.CreatedUtc).Select(record => record.Ticket).ToList();
    }

    /// <summary>服务器检查独立配置和命令可用性；本地不读取配置内容，不执行所选 SQL。</summary>
    public static RemoteSqlExecutionResult Preflight(RemotePublishSettings settings, string configurationPath,
        Func<string, bool> trustHost, Action<string> log)
    {
        try
        {
            var snapshot = ValidateSettings(settings);
            var ticket = CreateTicket(snapshot, configurationPath, "", new(), "");
            using var connection = new RemotePublishManager.RemoteConnection(snapshot, trustHost);
            connection.Connect();
            ticket.HostKeyFingerprint = Fingerprint(snapshot.HostKeyFingerprint);
            var helper = PrepareHelper(connection, ticket);
            log("正在检查服务器上的 SQL 执行配置，数据库连接内容不会传回本机。");
            var result = Invoke(connection, ticket, helper, "Preflight", log);
            if (result.Success && !IsHash(result.ConfigurationHash)) throw new IOException("Invalid configuration fingerprint");
            result.HostKeyFingerprint = ticket.HostKeyFingerprint;
            return result;
        }
        catch
        {
            return Failure("服务器 SQL 预检失败；请检查 SSH/SFTP 权限、配置路径与服务器执行器要求。未执行 SQL。");
        }
    }

    /// <summary>按顺序执行已上传批次的校验副本。发送后任何不确定错误均保留 Pending。</summary>
    public static RemoteSqlExecutionResult Execute(ScriptUpdatePlan plan, IReadOnlyList<string> orderedSqlPaths,
        RemotePublishSettings settings, string remoteRunDirectory, string configurationPath, string workDirectory,
        Func<string, bool> trustHost, Action<string> log, string expectedConfigurationHash = "",
        Action<RemoteSqlExecutionTicket>? prepared = null)
    {
        RemoteSqlExecutionTicket? ticket = null;
        FileStream? requestGate = null;
        string? root = null;
        var recorded = false;
        var sent = false;
        try
        {
            var snapshot = ValidateSettings(settings);
            var files = SelectSql(plan, orderedSqlPaths);
            if (!IsHash(expectedConfigurationHash)) throw new InvalidOperationException("请重新预检服务器配置后执行。");
            ticket = CreateTicket(snapshot, configurationPath, remoteRunDirectory, files, expectedConfigurationHash);
            root = StoreRoot(workDirectory);
            using var connection = new RemotePublishManager.RemoteConnection(snapshot, trustHost);
            connection.Connect();
            ticket.HostKeyFingerprint = Fingerprint(snapshot.HostKeyFingerprint);
            using (var storeGate = OpenStoreLock(root))
            {
                if (ReadLatestRecords(root).Any(record => record.Result.Pending && SameExecutionScope(record.Ticket, ticket)))
                    return Failure("此服务器配置仍有待确认的 SQL 请求，请先查询或人工核查原请求。未发送新执行请求。");
                var directory = RequestDirectory(root, ticket.RequestId);
                Directory.CreateDirectory(directory);
                requestGate = OpenRequestLock(directory);
                SaveRecordUnlocked(root, ticket, Pending(ticket, "执行请求已登记，等待发送。"));
                recorded = true;
            }
            var helper = PrepareHelper(connection, ticket);
            // 网页桥接先保存原请求身份；保存失败时绝不发送 SQL，重开后只能查询此请求。
            prepared?.Invoke(ticket);
            log("已登记 SQL 请求 " + ticket.RequestId + "，现在发送一次执行请求；不自动重试。");
            sent = true;
            var result = Invoke(connection, ticket, helper, "Execute", log);
            SaveRecord(root, ticket, result);
            return result;
        }
        catch
        {
            var result = sent && ticket != null
                ? Pending(ticket, "SQL 执行结果待确认，请查询原请求；不要重新执行。")
                : Failure("SQL 执行请求未发送；请检查所选 SQL、服务器预检结果和本地执行记录。");
            if (ticket != null)
            {
                AttachIdentity(result, ticket);
                if (recorded && root != null)
                {
                    try { SaveRecord(root, ticket, result); }
                    catch { return Pending(ticket, "本地 SQL 记录未能完成记账，请修复记录访问并查询原请求；不要重新执行。"); }
                }
            }
            return result;
        }
        finally { requestGate?.Dispose(); }
    }

    /// <summary>只查询原请求，核对连接及指纹；最终状态保存成功后才解除本地 Pending。</summary>
    public static RemoteSqlExecutionResult Query(RemoteSqlExecutionTicket ticket, RemotePublishSettings settings,
        string workDirectory, Func<string, bool> trustHost, Action<string> log)
        => Inspect(ticket, settings, workDirectory, trustHost, log, acknowledge: false);

    /// <summary>仅供用户明确人工核查后调用；服务器仍运行或占锁时保留 Pending，不重发 SQL。</summary>
    public static RemoteSqlExecutionResult Acknowledge(RemoteSqlExecutionTicket ticket, RemotePublishSettings settings,
        string workDirectory, Func<string, bool> trustHost, Action<string> log)
        => Inspect(ticket, settings, workDirectory, trustHost, log, acknowledge: true);

    private static RemoteSqlExecutionResult Inspect(RemoteSqlExecutionTicket requested, RemotePublishSettings settings,
        string workDirectory, Func<string, bool> trustHost, Action<string> log, bool acknowledge)
    {
        RemoteSqlExecutionTicket? ticket = null;
        try
        {
            ArgumentNullException.ThrowIfNull(requested);
            var root = StoreRoot(workDirectory);
            using var requestGate = OpenRequestLock(RequestDirectory(root, requested.RequestId));
            StoredRecord record;
            using (var storeGate = OpenStoreLock(root)) record = ReadRequest(RequestDirectory(root, requested.RequestId));
            ticket = record.Ticket;
            var snapshot = ValidateSettings(settings);
            ValidateIdentity(ticket, snapshot);
            if (!SameTicketIdentity(ticket, requested)) throw new IOException("执行请求身份与本地记录不一致。");
            if (!record.Result.Pending) return record.Result;
            snapshot.HostKeyFingerprint = ticket.HostKeyFingerprint;
            using var connection = new RemotePublishManager.RemoteConnection(snapshot, trustHost);
            connection.Connect();
            var mode = acknowledge ? "Acknowledge" : "Query";
            var helper = PrepareHelper(connection, ticket);
            log((acknowledge ? "正在核查服务器是否允许人工解除请求：" : "正在查询原 SQL 请求：") + ticket.RequestId);
            var result = Invoke(connection, ticket, helper, mode, log);
            SaveRecord(root, ticket, result);
            return result;
        }
        catch
        {
            return Pending(ticket ?? requested, "原 SQL 请求仍待确认；请检查本地记录及对应服务器连接，稍后查询。未重新执行 SQL。");
        }
    }

    private static List<RemoteSqlExecutionFileHash> SelectSql(ScriptUpdatePlan plan, IReadOnlyList<string> orderedSqlPaths)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(orderedSqlPaths);
        if (orderedSqlPaths.Count is < 1 or > 10000) throw new InvalidOperationException("请选择要执行的 SQL 文件。");
        var available = plan.Files.ToDictionary(file => file.RelativePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RemoteSqlExecutionFileHash>();
        foreach (var path in orderedSqlPaths)
        {
            var relative = path.Replace('\\', '/');
            if (!RemotePublishManager.IsSafeRelativePath(relative) || !relative.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                !selected.Add(relative) || !available.TryGetValue(relative, out var file) || !IsHash(file.Sha256) || file.Length < 0)
                throw new InvalidOperationException("执行清单必须是预览中不重复的 SQL 文件。");
            result.Add(new() { RelativePath = file.RelativePath.Replace('\\', '/'), Sha256 = file.Sha256, Length = file.Length });
        }
        return result;
    }

    private static RemotePublishSettings ValidateSettings(RemotePublishSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.Copy();
        var errors = RemotePublishManager.Validate(new ServiceConfig { Publish = snapshot }, forPublish: false);
        if (errors.Count > 0) throw new InvalidOperationException("SSH/SFTP 连接配置不完整。");
        snapshot.RemoteDirectory = WindowsPath(snapshot.RemoteDirectory);
        snapshot.SftpParentDirectory = SftpParent(snapshot);
        return snapshot;
    }

    private static RemoteSqlExecutionTicket CreateTicket(RemotePublishSettings settings, string configurationPath,
        string uploadDirectory, List<RemoteSqlExecutionFileHash> files, string configurationHash)
    {
        var id = Guid.NewGuid().ToString("N");
        var target = WindowsPath(settings.RemoteDirectory);
        var config = WindowsPath(configurationPath);
        var stage = ExecutionRoot(target);
        if (!config.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Overlaps(config, target) || Overlaps(config, stage))
            throw new InvalidOperationException("服务器配置必须是上传目标和执行目录以外的独立 JSON 文件。");
        var upload = string.IsNullOrWhiteSpace(uploadDirectory) ? "" : WindowsPath(uploadDirectory);
        var uploadRoot = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-publish");
        if (upload.Length > 0 && (!PathEquals(Path.GetDirectoryName(upload)!, uploadRoot) || Overlaps(config, upload)))
            throw new InvalidOperationException("上传批次路径不属于当前服务器目标。");
        return new RemoteSqlExecutionTicket
        {
            RequestId = id, Host = settings.Host.Trim().ToLowerInvariant(), Port = settings.Port, Username = settings.Username,
            HostKeyFingerprint = settings.HostKeyFingerprint, RemoteDirectory = target, SftpParentDirectory = SftpParent(settings),
            ConfigurationPath = config, ConfigurationHash = configurationHash, RemoteRunDirectory = upload,
            ExecutionDirectory = Path.Combine(stage, id), CreatedUtc = DateTimeOffset.UtcNow, OrderedFiles = files,
            Files = files.Select(file => new RemoteSqlExecutionFileResult { RelativePath = file.RelativePath }).ToList()
        };
    }

    private static PreparedHelper PrepareHelper(RemotePublishManager.RemoteConnection connection, RemoteSqlExecutionTicket ticket)
    {
        var helperDirectory = Path.Combine(ExecutionRoot(ticket.RemoteDirectory), "helpers", Guid.NewGuid().ToString("N"));
        var marker = Guid.NewGuid().ToString("N");
        var bootstrap = PathHelpers + Value("target", ticket.RemoteDirectory) + Value("helper", helperDirectory) +
            Value("execution", ticket.ExecutionDirectory) + Value("marker", marker) + """
            Assert-SafePath $target
            Assert-SafePath $helper
            Assert-SafePath $execution
            if (Test-Path -LiteralPath $helper) { throw 'HelperExists' }
            [IO.Directory]::CreateDirectory($helper) | Out-Null
            [IO.File]::WriteAllText((Join-Path $helper 'mapping.txt'), $marker, (New-Object Text.UTF8Encoding($false)))
            """;
        RunCommand(connection.Ssh, bootstrap, TimeSpan.FromMinutes(2));
        var sftpDirectory = MapToSftp(ticket, helperDirectory);
        if (ReadRemoteText(connection.Sftp, sftpDirectory + "/mapping.txt") != marker)
            throw new IOException("服务器目录与 SFTP 映射不一致。");
        var request = JsonSerializer.Serialize(new
        {
            ticket.RequestId, ticket.ConfigurationPath, ticket.ExecutionDirectory,
            TargetDirectory = ticket.RemoteDirectory, ticket.RemoteDirectory,
            UploadRunDirectory = ticket.RemoteRunDirectory, ExpectedConfigurationHash = ticket.ConfigurationHash,
            Files = ticket.OrderedFiles.Select(file => new { file.RelativePath, file.Sha256 }).ToArray()
        });
        var runner = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(RemoteSqlExecutionScript.Content)).ToArray();
        using (var stream = new MemoryStream(runner)) connection.Sftp.UploadFile(stream, sftpDirectory + "/runner.ps1", false);
        var requestBytes = Encoding.UTF8.GetBytes(request);
        using (var stream = new MemoryStream(requestBytes)) connection.Sftp.UploadFile(stream, sftpDirectory + "/request.json", false);
        return new(helperDirectory, sftpDirectory, Convert.ToHexString(SHA256.HashData(runner)), Convert.ToHexString(SHA256.HashData(requestBytes)));
    }

    private static RemoteSqlExecutionResult Invoke(RemotePublishManager.RemoteConnection connection,
        RemoteSqlExecutionTicket ticket, PreparedHelper helper, string mode, Action<string> log)
    {
        var script = PathHelpers + Value("runner", Path.Combine(helper.WindowsDirectory, "runner.ps1")) +
            Value("request", Path.Combine(helper.WindowsDirectory, "request.json")) + Value("runnerHash", helper.RunnerHash) +
            Value("requestHash", helper.RequestHash) + Value("mode", mode) + """
            Assert-SafePath $runner
            Assert-SafePath $request
            if ((Get-FileHash -LiteralPath $runner -Algorithm SHA256).Hash -ne $runnerHash -or
                (Get-FileHash -LiteralPath $request -Algorithm SHA256).Hash -ne $requestHash) { throw 'HelperHashMismatch' }
            & $runner -Mode $mode -RequestPath $request
            """;
        using var command = connection.Ssh.CreateCommand(CommandText(script));
        command.CommandTimeout = mode == "Execute" ? TimeSpan.FromMinutes(60) : TimeSpan.FromMinutes(2);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var operation = command.BeginExecute();
        var progress = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (!operation.IsCompleted)
        {
            if (timer.Elapsed >= command.CommandTimeout) throw new TimeoutException("SQL request result timeout");
            if (mode == "Execute")
            {
                var statusPath = MapToSftp(ticket, ticket.ExecutionDirectory) + "/status.json";
                if (connection.Sftp.Exists(statusPath))
                {
                    var current = ParseResult(ReadRemoteText(connection.Sftp, statusPath), ticket, mode);
                    ticket.Files = current.Files;
                    foreach (var file in current.Files)
                    {
                        if (file.State != "NotStarted" && (!progress.TryGetValue(file.RelativePath, out var previous) || previous != file.State))
                            log(file.RelativePath + "：" + FileMessage(file.State));
                        progress[file.RelativePath] = file.State;
                    }
                }
            }
            operation.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(1));
        }
        var output = command.EndExecute(operation);
        if (command.ExitStatus is not 0) throw new IOException("服务器执行器未返回正常结果。");
        return ParseResult(output, ticket, mode);
    }

    private static RemoteSqlExecutionResult ParseResult(string json, RemoteSqlExecutionTicket ticket, string mode)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes) throw new IOException("执行状态超过允许大小。");
        var result = JsonSerializer.Deserialize<RemoteSqlExecutionResult>(json.TrimStart('\uFEFF'), JsonOptions)
            ?? throw new IOException("执行状态为空。");
        if (result.RequestId != ticket.RequestId || !PathEquals(result.RemoteRunDirectory, ticket.ExecutionDirectory) ||
            result.State is not ("Ready" or "Running" or "Succeeded" or "Failed" or "Pending" or "Acknowledged") ||
            (result.State == "Ready" && mode != "Preflight") || (result.State == "Acknowledged" && mode != "Acknowledge" && mode != "Query"))
            throw new IOException("服务器返回的执行请求身份或状态不匹配。");
        if (result.Files == null || result.Files.Count != ticket.OrderedFiles.Count)
            throw new IOException("服务器返回的 SQL 清单不匹配。");
        for (var index = 0; index < result.Files.Count; index++)
        {
            var file = result.Files[index];
            if (file.RelativePath != ticket.OrderedFiles[index].RelativePath || file.State is not ("NotStarted" or "Running" or "Succeeded" or "Failed"))
                throw new IOException("服务器返回的 SQL 文件状态不匹配。");
            if ((file.State == "Succeeded" && file.ExitCode != 0) ||
                (file.State == "Failed" && (file.ExitCode == null || file.ExitCode == 0)))
                throw new IOException("服务器 SQL 退出码与状态不一致。");
            file.Message = FileMessage(file.State);
        }
        if (result.State == "Succeeded" && result.Files.Any(file => file.State != "Succeeded"))
            throw new IOException("服务器成功状态与 SQL 文件状态不一致。");
        if (result.State == "Failed" && result.Files.Any(file => file.State == "Running"))
            throw new IOException("服务器失败状态仍包含运行中的 SQL。");
        result.Pending = result.State is "Pending" or "Running";
        result.Success = result.State is "Ready" or "Succeeded";
        result.Message = StateMessage(result.State, result.ErrorCode);
        result.ErrorCode = ErrorCodes.Contains(result.ErrorCode ?? "") ? result.ErrorCode ?? "" : "";
        result.ConfigurationHash = IsHash(result.ConfigurationHash) ? result.ConfigurationHash.ToUpperInvariant() : "";
        result.HostKeyFingerprint = ticket.HostKeyFingerprint;
        return result;
    }

    private static string StateMessage(string state, string errorCode)
    {
        if (state == "Failed") return errorCode switch
        {
            "ConfigurationUnreadable" => "服务器配置文件无法读取，请检查路径与账号读取权限。",
            "ConfigurationInvalid" or "DatabaseRequired" or "ConnectionOptionsUnsupported" => "服务器 SQL 配置不完整或含不支持的连接选项，请在服务器核对。",
            "ConfigurationProtected" => "服务器配置不能位于脚本上传目录或执行工作目录内。",
            "ConfigurationChanged" => "服务器 SQL 配置已变化，请重新预检；未自动重试。",
            "SqlCmdUnavailable" or "SqlCmdUnsupported" or "EncryptionUnsupported" => "服务器 sqlcmd 不可用或不支持所需连接/加密选项。",
            "ConnectionFailed" => "服务器数据库连接预检失败，请在服务器检查配置。",
            "SourceMismatch" => "服务器上传批次或脚本校验副本不匹配，已拒绝执行。",
            "EncodingInvalid" or "SqlCmdDirectiveUnsupported" => "SQL 编码或命令指令不受支持，请检查所选脚本。",
            "SqlFailed" => "SQL 执行失败，后续脚本未执行；请检查逐文件状态。",
            _ => "服务器 SQL 执行器报告失败，请检查服务器配置及逐文件状态；未自动重试。"
        };
        return state switch
        {
            "Ready" => "服务器 SQL 配置预检通过。", "Succeeded" => "所选 SQL 已按顺序执行完成。",
            "Running" => "服务器正在执行 SQL，请保持窗口打开或稍后查询原请求。",
            "Acknowledged" => "已记录人工核查，解除此请求的待确认状态；未重新执行 SQL。",
            _ => "SQL 执行结果待确认，请查询原请求；不要重新执行。"
        };
    }

    private static string FileMessage(string state) => state switch
    {
        "Running" => "正在执行", "Succeeded" => "执行成功", "Failed" => "执行失败", _ => "未执行"
    };

    private static string ReadRemoteText(SftpClient client, string path)
    {
        using var stream = client.OpenRead(path);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxJsonBytes) throw new IOException("远端状态文件超过允许大小。");
            output.Write(buffer, 0, read);
        }
        return new UTF8Encoding(false, true).GetString(output.ToArray()).TrimStart('\uFEFF');
    }

    private static void RunCommand(SshClient client, string script, TimeSpan timeout)
    {
        using var command = client.CreateCommand(CommandText(script));
        command.CommandTimeout = timeout;
        command.Execute();
        if (command.ExitStatus is not 0) throw new IOException("远端准备步骤失败。");
    }

    private static string CommandText(string script)
    {
        var wrapper = "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;try {\n" +
            script + "\n} catch { [Console]::Error.WriteLine('SQL_RUNNER_COMMAND_FAILED');exit 1 }";
        var command = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapper));
        if (command.Length > 30000) throw new IOException("远端调用路径过长。");
        return command;
    }

    private static string Value(string name, string value) => "$" + name + "=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "'))\n";

    private static string MapToSftp(RemoteSqlExecutionTicket ticket, string path)
    {
        var parent = Path.GetDirectoryName(ticket.RemoteDirectory)!;
        if (!IsInside(path, parent)) throw new IOException("远端辅助目录超出目标父目录。");
        return ticket.SftpParentDirectory.TrimEnd('/') + "/" + Path.GetRelativePath(parent, path).Replace('\\', '/');
    }

    private static string WindowsPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 || !Regex.IsMatch(path, "^[A-Za-z]:[\\\\/]") ||
            !RemotePublishManager.IsSafeRelativePath(path[3..].TrimEnd('\\', '/')))
            throw new InvalidOperationException("请使用具体且安全的服务器 Windows 路径。");
        return Path.GetFullPath(path).TrimEnd('\\', '/');
    }

    private static string SftpParent(RemotePublishSettings settings)
    {
        var parent = string.IsNullOrWhiteSpace(settings.SftpParentDirectory)
            ? "/" + Path.GetDirectoryName(WindowsPath(settings.RemoteDirectory))!.Replace('\\', '/')
            : settings.SftpParentDirectory.Replace('\\', '/').TrimEnd('/');
        if (parent.Length == 0) parent = "/";
        if (!parent.StartsWith('/') || parent.Length > 1024 || parent.Any(c => c < 32) ||
            parent.Split('/').Skip(1).Any(part => part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')))
            throw new InvalidOperationException("SFTP 父目录映射必须是安全的绝对路径。");
        return parent;
    }

    private static string ExecutionRoot(string target) => Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-sql-execution");
    private static bool PathEquals(string left, string right) => string.Equals(left.Replace('/', '\\').TrimEnd('\\'), right.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private static bool IsInside(string path, string root) => path.StartsWith(root.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase);
    private static bool Overlaps(string left, string right) => PathEquals(left, right) || IsInside(left, right) || IsInside(right, left);
    private static bool IsHash(string value) => value != null && Regex.IsMatch(value, "^[0-9a-fA-F]{64}$");
    private static string Fingerprint(string fingerprint)
    {
        var value = (fingerprint ?? "").Trim().TrimEnd('=');
        if (!Regex.IsMatch(value, @"^SHA256:[A-Za-z0-9+/]{43}$")) throw new IOException("服务器指纹尚未确认。");
        return value;
    }

    private static void ValidateIdentity(RemoteSqlExecutionTicket ticket, RemotePublishSettings settings)
    {
        var expectedFingerprint = Fingerprint(ticket.HostKeyFingerprint);
        if (!ticket.Host.Equals(settings.Host.Trim(), StringComparison.OrdinalIgnoreCase) || ticket.Port != settings.Port ||
            ticket.Username != settings.Username || (!string.IsNullOrWhiteSpace(settings.HostKeyFingerprint) &&
                expectedFingerprint != Fingerprint(settings.HostKeyFingerprint)) ||
            !PathEquals(ticket.RemoteDirectory, settings.RemoteDirectory) || ticket.SftpParentDirectory != SftpParent(settings))
            throw new IOException("请选择与原执行请求一致的服务器连接和目录映射。");
    }

    private static bool SameExecutionScope(RemoteSqlExecutionTicket left, RemoteSqlExecutionTicket right)
        => left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port && PathEquals(left.ConfigurationPath, right.ConfigurationPath);

    private static bool SameTicketIdentity(RemoteSqlExecutionTicket left, RemoteSqlExecutionTicket right)
        => left.RequestId == right.RequestId && left.Host == right.Host && left.Port == right.Port && left.Username == right.Username &&
            left.HostKeyFingerprint == right.HostKeyFingerprint && PathEquals(left.RemoteDirectory, right.RemoteDirectory) &&
            left.SftpParentDirectory == right.SftpParentDirectory && PathEquals(left.ConfigurationPath, right.ConfigurationPath) &&
            left.ConfigurationHash == right.ConfigurationHash && PathEquals(left.RemoteRunDirectory, right.RemoteRunDirectory) &&
            PathEquals(left.ExecutionDirectory, right.ExecutionDirectory) &&
            left.OrderedFiles.Select(file => (file.RelativePath, file.Sha256, file.Length))
                .SequenceEqual(right.OrderedFiles.Select(file => (file.RelativePath, file.Sha256, file.Length)));

    private static string StoreRoot(string workDirectory)
    {
        if (string.IsNullOrWhiteSpace(workDirectory) || !Path.IsPathFullyQualified(workDirectory))
            throw new IOException("本地 SQL 执行记录目录无效。");
        var root = Path.Combine(Path.GetFullPath(workDirectory), "SqlExecutions");
        AssertLocalSafe(root);
        Directory.CreateDirectory(root);
        AssertLocalSafe(root);
        return root;
    }

    private static void AssertLocalSafe(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("本地 SQL 执行记录不能位于链接路径。");
    }

    private static FileStream OpenStoreLock(string root)
    {
        var path = Path.Combine(root, ".store.lock");
        AssertLocalSafe(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static FileStream OpenRequestLock(string directory)
    {
        AssertLocalSafe(directory);
        var path = Path.Combine(directory, ".request.lock");
        AssertLocalSafe(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static string RequestDirectory(string root, string requestId)
    {
        if (!Guid.TryParseExact(requestId, "N", out _)) throw new IOException("SQL 请求编号无效。");
        return Path.Combine(root, requestId);
    }

    private static List<StoredRecord> ReadLatestRecords(string root)
    {
        var result = new List<StoredRecord>();
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) throw new IOException("本地 SQL 执行记录目录异常。");
            result.Add(ReadRequest(directory));
        }
        return result;
    }

    private static StoredRecord ReadRequest(string directory)
    {
        AssertLocalSafe(directory);
        var records = new List<(StoredRecord Record, bool Committed)>();
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            if (Path.GetFileName(path) == ".request.lock") continue;
            var match = Regex.Match(Path.GetFileName(path), @"^record-(\d{10})(?:\.[a-f0-9]{32}\.pending|\.json)$");
            if (!match.Success) throw new IOException("本地 SQL 执行记录文件名异常。");
            AssertLocalSafe(path);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is < 1 or > MaxJsonBytes) throw new IOException("本地 SQL 执行记录不完整或过大。");
            StoredRecord record;
            try { record = JsonSerializer.Deserialize<StoredRecord>(input, RecordOptions) ?? throw new JsonException(); }
            catch (JsonException) { throw new IOException("本地 SQL 执行记录损坏，请保留原文件并人工核查：" + path); }
            ValidateRecord(record, Path.GetFileName(directory), long.Parse(match.Groups[1].Value));
            record.Result.Message = StateMessage(record.Result.State, record.Result.ErrorCode);
            record.Result.ErrorCode = ErrorCodes.Contains(record.Result.ErrorCode ?? "") ? record.Result.ErrorCode ?? "" : "";
            records.Add((record, path.EndsWith(".json", StringComparison.Ordinal)));
        }
        if (records.Count == 0) throw new IOException("本地 SQL 请求缺少记录，不能视为执行完成。");
        var latest = records.OrderByDescending(item => item.Record.Sequence).ThenByDescending(item => item.Committed).First();
        if (records.Any(item => !SameTicketIdentity(item.Record.Ticket, latest.Record.Ticket)))
            throw new IOException("本地 SQL 请求的历史身份不一致。");
        if (!latest.Committed)
        {
            latest.Record.Result = Pending(latest.Record.Ticket, "上次本地记账未完成，请查询原 SQL 请求。");
            latest.Record.Ticket.State = "Pending";
        }
        return latest.Record;
    }

    private static void ValidateRecord(StoredRecord record, string requestId, long sequence)
    {
        if (record.Ticket == null || record.Result == null) throw new IOException("本地 SQL 执行记录缺少必要内容。");
        var ticket = record.Ticket;
        if (record.Version != 1 || record.Sequence != sequence || sequence < 1 || ticket.RequestId != requestId ||
            record.Result.RequestId != requestId || string.IsNullOrWhiteSpace(ticket.Host) || string.IsNullOrWhiteSpace(ticket.Username) ||
            ticket.Port is < 1 or > 65535 || ticket.CreatedUtc == default || !IsHash(ticket.ConfigurationHash) ||
            ticket.OrderedFiles == null || ticket.OrderedFiles.Count is < 1 or > 10000)
            throw new IOException("本地 SQL 执行记录字段异常。");
        Fingerprint(ticket.HostKeyFingerprint);
        WindowsPath(ticket.ConfigurationPath);
        WindowsPath(ticket.RemoteDirectory);
        WindowsPath(ticket.RemoteRunDirectory);
        if (!PathEquals(WindowsPath(ticket.ExecutionDirectory), Path.Combine(ExecutionRoot(ticket.RemoteDirectory), ticket.RequestId)))
            throw new IOException("本地 SQL 执行目录异常。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ticket.OrderedFiles)
            if (!RemotePublishManager.IsSafeRelativePath(file.RelativePath) || !file.RelativePath.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                !IsHash(file.Sha256) || file.Length < 0 || !names.Add(file.RelativePath)) throw new IOException("本地 SQL 执行清单异常。");
        if (record.Result.Files == null || record.Result.Files.Count != ticket.OrderedFiles.Count ||
            record.Result.Files.Where((file, index) => file.RelativePath != ticket.OrderedFiles[index].RelativePath ||
                file.State is not ("NotStarted" or "Running" or "Succeeded" or "Failed")).Any() ||
            record.Result.State is not ("Pending" or "Running" or "Succeeded" or "Failed" or "Acknowledged") ||
            record.Result.Pending != (record.Result.State is "Pending" or "Running") ||
            record.Result.Success != (record.Result.State == "Succeeded") ||
            (record.Result.State == "Succeeded" && record.Result.Files.Any(file => file.State != "Succeeded" || file.ExitCode != 0)) ||
            (record.Result.State == "Failed" && record.Result.Files.Any(file => file.State == "Running")) ||
            !PathEquals(record.Result.RemoteRunDirectory, ticket.ExecutionDirectory))
            throw new IOException("本地 SQL 执行结果字段异常。");
        foreach (var file in record.Result.Files) file.Message = FileMessage(file.State);
        ticket.State = record.Result.State;
        ticket.Files = record.Result.Files;
    }

    private static void SaveRecord(string root, RemoteSqlExecutionTicket ticket, RemoteSqlExecutionResult result)
    {
        using var gate = OpenStoreLock(root);
        SaveRecordUnlocked(root, ticket, result);
    }

    private static void SaveRecordUnlocked(string root, RemoteSqlExecutionTicket ticket, RemoteSqlExecutionResult result)
    {
        var directory = RequestDirectory(root, ticket.RequestId);
        AssertLocalSafe(directory);
        var files = Directory.EnumerateFiles(directory, "record-*").ToList();
        var sequence = files.Count == 0 ? 1 : ReadRequest(directory).Sequence + 1;
        ticket.State = result.State;
        ticket.Files = result.Files;
        var record = new StoredRecord { Sequence = sequence, Ticket = ticket, Result = result };
        ValidateRecord(record, ticket.RequestId, sequence);
        var final = Path.Combine(directory, $"record-{sequence:0000000000}.json");
        var pending = Path.Combine(directory, $"record-{sequence:0000000000}.{Guid.NewGuid():N}.pending");
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, record, RecordOptions);
            stream.Flush(true);
        }
        // 每次提交保留旧记录；中断的 pending 也保留，重开时只能保守恢复为待确认。
        File.Move(pending, final);
    }

    private static RemoteSqlExecutionResult Failure(string message) => new() { State = "Failed", Message = message };
    private static RemoteSqlExecutionResult Pending(RemoteSqlExecutionTicket? ticket, string message)
    {
        var result = new RemoteSqlExecutionResult { State = "Pending", Pending = true, Message = message };
        if (ticket != null) AttachIdentity(result, ticket);
        return result;
    }
    private static void AttachIdentity(RemoteSqlExecutionResult result, RemoteSqlExecutionTicket ticket)
    {
        result.RequestId = ticket.RequestId;
        result.RemoteRunDirectory = ticket.ExecutionDirectory;
        result.HostKeyFingerprint = ticket.HostKeyFingerprint;
        result.ConfigurationHash = ticket.ConfigurationHash;
        result.Files = ticket.Files.Select(file => new RemoteSqlExecutionFileResult
        {
            RelativePath = file.RelativePath, State = file.State, Message = FileMessage(file.State), ExitCode = file.ExitCode
        }).ToList();
    }

    private const string PathHelpers = """
        function Assert-SafePath([string]$path) {
            if ($path -notmatch '^[A-Za-z]:[\\/]') { throw 'UnsafePath' }
            $full = [IO.Path]::GetFullPath($path)
            $current = $full
            while ($current) {
                if (Test-Path -LiteralPath $current) {
                    $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
                    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'LinkedPath' }
                }
                $current = [IO.Path]::GetDirectoryName($current)
            }
        }
        """;
}
