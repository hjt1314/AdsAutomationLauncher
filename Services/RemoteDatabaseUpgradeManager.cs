using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

public sealed record DatabaseUpgradeConfiguration(string ConfigurationPath, string ExpectedServer, string ExpectedDatabase, string BackupDirectory);
public sealed record DatabaseUpgradeMigration(string Id, string RelativePath, string Sha256, string SourcePath);
public sealed record PreparedDatabaseUpgrade(string RequestId, string ExecutionDirectory, string RunnerHash, string RequestHash, string ConnectionIdentity, string ReleaseId, string PlanHash, string DatabaseConfigurationIdentity);
public sealed record DatabaseUpgradeResult(string State, string Message, string RequestId)
{
    public bool Success => State == "Succeeded";
    public bool Pending => State is "Pending" or "Running";
}

/// <summary>固定数据库身份并备份后执行有事务契约的增量；Execute 只能发送一次，未知结果只能 Query。</summary>
public static class RemoteDatabaseUpgradeManager
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Value(string name, string value) => "$" + name + "=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "'))\n";
    private static string Command(string script) => "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;\n" + script));
    private static string Identity(RemotePublishSettings p) => Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { p.Host, p.Port, p.Username, p.HostKeyFingerprint, p.RemoteDirectory, p.SftpParentDirectory })));

    /// <summary>在数据库升级前备份程序和配置，并取得批次目录租约；未知结果时租约保留供核查。</summary>
    public static void PrepareServiceBackup(RemotePublishSettings settings, string releaseId)
        => RunLeaseOperation(settings, releaseId, RemoteDatabaseUpgradeScript.BackupContent, TimeSpan.FromMinutes(30));

    public static void CompleteServiceLease(RemotePublishSettings settings, string releaseId)
        => RunLeaseOperation(settings, releaseId, RemoteDatabaseUpgradeScript.CompleteLeaseContent, TimeSpan.FromMinutes(2));

    private static void RunLeaseOperation(RemotePublishSettings settings, string releaseId, string script, TimeSpan timeout)
    {
        if (!Guid.TryParse(releaseId, out _) || string.IsNullOrWhiteSpace(settings.HostKeyFingerprint)) throw new InvalidOperationException("批次或服务器身份无效。");
        using var connection = new RemotePublishManager.RemoteConnection(settings.Copy(), _ => false); connection.Connect();
        using var command = connection.Ssh.CreateCommand(Command(PathGuards + Value("target", settings.RemoteDirectory) + Value("releaseId", releaseId) + script));
        command.CommandTimeout = timeout; command.Execute();
        if (command.ExitStatus != 0) throw new IOException("程序备份或批次目录租约未完成，请核查原批次。");
    }

    public static PreparedDatabaseUpgrade Prepare(RemotePublishSettings settings, DatabaseUpgradeConfiguration configuration,
        string releaseId, string planHash, IReadOnlyList<DatabaseUpgradeMigration> migrations, string workDirectory, Action<string> log)
    {
        Validate(settings, configuration, migrations);
        if (!Guid.TryParse(releaseId, out _) || !Regex.IsMatch(planHash, "^[a-fA-F0-9]{64}$")) throw new InvalidOperationException("发布身份无效。");
        var requestId = Guid.NewGuid().ToString("N");
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.RemoteDirectory));
        var stage = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-sql-execution");
        var execution = Path.Combine(stage, requestId);
        var inputs = Path.Combine(execution, "inputs");
        using var connection = SshStartupRetry.Connect(() => new RemotePublishManager.RemoteConnection(settings.Copy(), _ => false), c => c.Connect(), log);
        using (var command = connection.Ssh.CreateCommand(Command(PathGuards + Value("execution", execution) + Value("inputs", inputs) + "Assert-Safe $execution; if(Test-Path -LiteralPath $execution){throw 'ExecutionExists'};[IO.Directory]::CreateDirectory($inputs)|Out-Null")))
        { command.CommandTimeout = TimeSpan.FromMinutes(2); command.Execute(); if (command.ExitStatus != 0) throw new IOException("无法准备服务器数据库执行目录。"); }
        foreach (var migration in migrations)
        {
            var bytes = File.ReadAllBytes(migration.SourcePath);
            if (!Hash(bytes).Equals(migration.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("SQL 内容已变化，请重新分析 main。");
            using var stream = new MemoryStream(bytes);
            connection.Sftp.UploadFile(stream, SftpPath(settings, Path.Combine(inputs, migration.Id + ".sql")), false);
        }
        var runnerBytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(RemoteDatabaseUpgradeScript.Content)).ToArray();
        using (var stream = new MemoryStream(runnerBytes)) connection.Sftp.UploadFile(stream, SftpPath(settings, Path.Combine(execution, "runner.ps1")), false);
        object Request(string configurationHash) => new
        {
            RequestId = requestId, ReleaseId = releaseId, PlanHash = planHash,
            ConfigurationPath = Path.GetFullPath(configuration.ConfigurationPath), ExpectedConfigurationHash = configurationHash,
            configuration.ExpectedServer, configuration.ExpectedDatabase, BackupDirectory = Path.GetFullPath(configuration.BackupDirectory),
            RemoteDirectory = target, ExecutionDirectory = execution, InputDirectory = inputs,
            UploadRunDirectory = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".ads-publish", requestId),
            Files = migrations.Select(m => new { m.RelativePath, m.Sha256 }).ToArray(),
            Migrations = migrations.Select(m => new { m.Id, m.RelativePath, m.Sha256 }).ToArray()
        };
        byte[] WriteRequest(string name, object request)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
            using var stream = new MemoryStream(bytes); connection.Sftp.UploadFile(stream, SftpPath(settings, Path.Combine(execution, name)), false); return bytes;
        }
        var preflight = WriteRequest("preflight-request.json", Request(""));
        var runnerHash = Hash(runnerBytes);
        using var result = JsonDocument.Parse(Invoke(connection, execution, "Preflight", "preflight-request.json", runnerHash, Hash(preflight)));
        var data = result.RootElement;
        if (data.GetProperty("State").GetString() != "Ready" || !data.TryGetProperty("ConfigurationHash", out var configurationHash) || !Regex.IsMatch(configurationHash.GetString() ?? "", "^[A-Fa-f0-9]{64}$")) throw new InvalidOperationException("数据库实例、配置、备份位置或 SQL 预检未通过，尚未升级数据库。");
        var execute = WriteRequest("execute-request.json", Request(configurationHash.GetString()!));
        var ticket = new PreparedDatabaseUpgrade(requestId, execution, runnerHash, Hash(execute), Identity(settings), releaseId, planHash, Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(configuration))));
        Directory.CreateDirectory(workDirectory);
        using (var file = new FileStream(Path.Combine(workDirectory, "database-ticket.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(file, ticket, Json); file.Flush(true); }
        log("数据库目标和 SQL 清单预检通过；尚未执行升级。");
        return ticket;
    }

    public static DatabaseUpgradeResult Execute(RemotePublishSettings settings, PreparedDatabaseUpgrade ticket, string workDirectory, Action<string> log)
    {
        if (Identity(settings) != ticket.ConnectionIdentity) throw new InvalidOperationException("数据库执行目标已变化。");
        RemotePublishManager.RemoteConnection connection;
        try { connection = SshStartupRetry.Connect(() => new RemotePublishManager.RemoteConnection(settings.Copy(), _ => false), c => c.Connect(), log); }
        catch { return new("Failed", "数据库 SSH 连接未建立，未发送备份或升级请求。", ticket.RequestId); }
        using var connected = connection;
        // 发送标记先落盘；即使进程在发送前后退出，也不能靠重新执行来猜测结果。
        using (var sent = new FileStream(Path.Combine(workDirectory, "database-sent.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(sent, new { ticket.RequestId, SentUtc = DateTime.UtcNow }, Json); sent.Flush(true); }
        log("数据库请求已登记，发送一次备份及增量升级请求。");
        try { return ParseResult(Invoke(connection, ticket.ExecutionDirectory, "Execute", "execute-request.json", ticket.RunnerHash, ticket.RequestHash), ticket); }
        catch { return new("Pending", "数据库执行结果不确定，请查询原请求；不要重新执行 SQL。", ticket.RequestId); }
    }

    public static DatabaseUpgradeResult Query(RemotePublishSettings settings, PreparedDatabaseUpgrade ticket)
    {
        if (Identity(settings) != ticket.ConnectionIdentity) return new("Pending", "连接目标变化，原 SQL 请求仍待核查。", ticket.RequestId);
        return InvokeResult(settings, ticket, "Query");
    }

    private static DatabaseUpgradeResult InvokeResult(RemotePublishSettings settings, PreparedDatabaseUpgrade ticket, string mode)
    {
        try
        {
            using var connection = new RemotePublishManager.RemoteConnection(settings.Copy(), _ => false); connection.Connect();
            return ParseResult(Invoke(connection, ticket.ExecutionDirectory, mode, "execute-request.json", ticket.RunnerHash, ticket.RequestHash), ticket);
        }
        catch { return new("Pending", "数据库连接或结果不确定，请查询原请求；不要重新执行 SQL。", ticket.RequestId); }
    }

    private static DatabaseUpgradeResult ParseResult(string json, PreparedDatabaseUpgrade ticket)
    {
            using var result = JsonDocument.Parse(json);
            var data = result.RootElement;
            if (data.GetProperty("RequestId").GetString() != ticket.RequestId) throw new IOException();
            var state = data.GetProperty("State").GetString();
            if (state is not ("Succeeded" or "Failed" or "Pending" or "Running")) throw new IOException();
            return new(state, state == "Succeeded" ? "数据库备份校验和增量升级已确认成功。" : state == "Failed" ? "数据库阶段失败，后续服务未发布；请技术核查服务器。" : "数据库结果待确认，请查询原请求；未重复执行。", ticket.RequestId);
    }

    private static string Invoke(RemotePublishManager.RemoteConnection connection, string directory, string mode, string requestName, string runnerHash, string requestHash)
    {
        var script = PathGuards + Value("runner", Path.Combine(directory, "runner.ps1")) + Value("request", Path.Combine(directory, requestName)) + Value("runnerHash", runnerHash) + Value("requestHash", requestHash) + Value("mode", mode) + """
Assert-Safe $runner; Assert-Safe $request
if((Get-FileHash -LiteralPath $runner -Algorithm SHA256).Hash -ne $runnerHash -or (Get-FileHash -LiteralPath $request -Algorithm SHA256).Hash -ne $requestHash){throw 'HelperChanged'}
& $runner -Mode $mode -RequestPath $request
""";
        using var command = connection.Ssh.CreateCommand(Command(script)); command.CommandTimeout = TimeSpan.FromMinutes(60);
        var output = command.Execute(); if (command.ExitStatus != 0 || output.Length > 65536) throw new IOException("数据库执行器未返回可核实的结果。"); return output;
    }

    private static string SftpPath(RemotePublishSettings settings, string windowsPath)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.RemoteDirectory)))!;
        var relative = Path.GetRelativePath(parent, windowsPath).Replace('\\', '/');
        if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative)) throw new InvalidOperationException("SFTP 路径越界。");
        return ("/" + settings.SftpParentDirectory.Trim().Replace('\\', '/').Trim('/') + "/" + relative).Replace("//", "/", StringComparison.Ordinal);
    }

    internal static void Validate(RemotePublishSettings settings, DatabaseUpgradeConfiguration configuration, IReadOnlyList<DatabaseUpgradeMigration> migrations)
    {
        if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint) || migrations.Count > 50 ||
            string.IsNullOrWhiteSpace(configuration.ExpectedServer) || string.IsNullOrWhiteSpace(configuration.ExpectedDatabase) ||
            configuration.ExpectedDatabase.Length > 128 || configuration.ExpectedServer.Any(char.IsControl) || configuration.ExpectedDatabase.Any(char.IsControl)) throw new InvalidOperationException("缺少固定的数据库实例、库名或迁移清单。");
        foreach (var path in new[] { settings.RemoteDirectory, configuration.ConfigurationPath, configuration.BackupDirectory })
            if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") || path.Split('\\', '/').Any(p => p is "." or "..")) throw new InvalidOperationException("仅支持明确的 Windows 本地绝对路径。");
        var target = Path.GetFullPath(settings.RemoteDirectory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        foreach (var path in new[] { configuration.ConfigurationPath, configuration.BackupDirectory })
            if (Path.GetFullPath(path).StartsWith(target, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("数据库配置和备份必须位于服务发布目录外。");
        if (migrations.Select(m => m.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != migrations.Count) throw new InvalidOperationException("迁移编号重复。");
        foreach (var m in migrations)
            if (!Regex.IsMatch(m.Id, "^[A-Za-z0-9_-]{1,100}$") || !Regex.IsMatch(m.Sha256, "^[A-Fa-f0-9]{64}$") || !File.Exists(m.SourcePath) || new FileInfo(m.SourcePath).Length > 8 * 1024 * 1024) throw new InvalidOperationException("SQL 文件或哈希不满足执行契约。");
    }

    private const string PathGuards = """
function Assert-Safe([string]$path){
 if($path -notmatch '^[A-Za-z]:[\\/]'){throw 'UnsafePath'}
 $cursor=[IO.Path]::GetFullPath($path)
 while($cursor){if(Test-Path -LiteralPath $cursor){if(((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)-ne 0){throw 'LinkedPath'}};$next=[IO.Path]::GetDirectoryName($cursor);if($next -eq $cursor){break};$cursor=$next}
}
""";
}
