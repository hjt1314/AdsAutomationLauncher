using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsLauncher.LocalAgent;

internal sealed record ManualSqlOperations(Func<RemotePublishResult> Upload,
    Func<string, Action<RemoteSqlExecutionTicket>, RemoteSqlExecutionResult> Execute);

internal static class ManualSqlRunner
{
    internal const string ExecutionPolicy = "scheduled-backup-v1";
    internal static (string Status, string Message) Run(AgentJob job, ConnectionSettings connection, ConfigurationSnapshot snapshot,
        string stateDirectory, JobJournal journal, Action mutation)
    {
        ManualSqlPlan.ValidateArguments(job.Arguments);
        var id = job.Arguments.GetProperty("planId").GetString()!;
        var root = Path.Combine(stateDirectory, "manual-sql", id); BackendReleaseRunner.AssertNoLinks(root); Directory.CreateDirectory(root);
        using var gate = new FileStream(Path.Combine(root, "task.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Action<string> log = s => journal.Log(job.Id, snapshot.Redactor.Clean(s, 4000));
        ManualSqlPlan plan;
        if (job.Action == "sql-preflight")
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = 6 * 1024 * 1024 };
            AgentRunner.ConfigureClientHeaders(client, connection);
            using var response = client.GetAsync(connection.BaseUrl + "/api/agent/sql-source?requestId=" + Uri.EscapeDataString(job.Id)).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            var raw = document.RootElement.GetProperty("plan"); plan = raw.Deserialize<ManualSqlPlan>(Program.Json) ?? throw new InvalidDataException(); plan.Validate(job, raw);
            WriteNew(Path.Combine(root, "plan.json"), Encoding.UTF8.GetBytes(raw.GetRawText()));
        }
        else
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "plan.json")));
            plan = document.RootElement.Deserialize<ManualSqlPlan>(Program.Json) ?? throw new InvalidDataException();plan.Validate(job, document.RootElement);
        }
        if (job.Action == "sql-query" ? !CredentialRevisionHistory.CanQuery(stateDirectory, snapshot, plan.Revision) : plan.Revision != snapshot.Revision)
            throw new InvalidDataException("配置变化，不能执行原 SQL 计划或查询不同目标。");
        var service = snapshot.Services.Single(s => s.Id == plan.ServiceId);
        var environment = ReadEnvironment(stateDirectory, plan);
        var environmentHash = EnvironmentHash(environment);
        var configuration = environment.Database!;
        var settings = SqlSettings(service.Publish, plan.Id);
        var states = Directory.GetFiles(root, "state-*.json").Order(StringComparer.Ordinal).ToArray();
        var state = states.Length == 0 ? new ManualSqlState { PlanHash = job.Arguments.GetProperty("planHash").GetString()!, EnvironmentHash = environmentHash,
            Result = new() { PlanId = plan.Id, Files = plan.Files.Select(f => new ManualSqlFileResult(f.Name, "NotStarted", "尚未执行。")).ToList() } }
            : JsonSerializer.Deserialize<ManualSqlState>(File.ReadAllBytes(states[^1]), Program.Json) ?? throw new InvalidDataException();
        if (state.PlanHash != job.Arguments.GetProperty("planHash").GetString() || state.EnvironmentHash != environmentHash || state.Result.PlanId != plan.Id) throw new InvalidDataException("环境登记或原 SQL 身份已变化。");
        state.Result.Target = new(configuration.ExpectedServer, configuration.ExpectedDatabase, configuration.BackupDirectory);
        void Save()
        {
            var next = Directory.GetFiles(root, "state-*.json").Length + 1;
            WriteNew(Path.Combine(root, "state-" + next.ToString("D8") + ".json"), JsonSerializer.SerializeToUtf8Bytes(state, Program.Json));
            journal.UpdateOutput(job.Id, new(JsonSerializer.Serialize(state.Result, Program.Json), DateTimeOffset.UtcNow));
        }
        try
        {
            if (job.Action == "sql-query")
            {
                QueryOriginal(state, journal.ManualExecutionPending(plan.Id),
                    () => RemoteSqlExecutionManager.Query(state.SqlTicket!, settings, root, _ => false, log),
                    () => RemoteDatabaseUpgradeManager.Query(service.Publish, state.BackupTicket!));
                Save(); journal.ResolveManualPending(plan.Id, state.Result);
                return ("succeeded", state.Result.Message);
            }
            if (job.Action == "sql-preflight")
            {
                Save();
                var preflight = RemoteSqlExecutionManager.Preflight(settings, configuration.ConfigurationPath, _ => false, log);
                if (!preflight.Success) throw new InvalidOperationException("手动 SQL 执行器预检失败。请核对服务器 sql-runner.json、SqlCmdPath、SSH 与数据库权限；尚未执行 SQL。");
                state.SqlConfigurationHash = preflight.ConfigurationHash;
                // 空迁移 Prepare 只核验实际实例、数据库和目录，不发送备份或用户 SQL。
                state.BackupTicket = RemoteDatabaseUpgradeManager.Prepare(service.Publish, configuration, plan.Id, state.PlanHash,
                    Array.Empty<DatabaseUpgradeMigration>(), Path.Combine(root, "backup"), log);
                state.ExecutionPolicy = ExecutionPolicy;
                state.Phase = "ready"; state.Result.State = "ready"; state.Result.Message = "实例、数据库、目录与手动 SQL 执行器预检通过；执行时不再同步备份，尚未执行所选 SQL。";
                Save(); return ("succeeded", state.Result.Message);
            }
            AssertReady(state, plan.CreatedAt);
            var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
            foreach (var file in plan.Files)
            {
                var local = BackendReleaseRunner.SourcePath(source, file.Name); Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                WriteNew(local, Convert.FromBase64String(file.ContentBase64));
            }
            var selected = RemoteScriptUpdateManager.SelectFolder(source);
            if (ConfigurationSnapshot.Read(connection).Revision != plan.Revision) throw new InvalidDataException("执行前配置变化，尚未执行 SQL。");
            var operations = new ManualSqlOperations(
                () => RemoteScriptUpdateManager.Update(selected, settings, Path.Combine(root, "uploads"), _ => false, log),
                (remote, prepared) => RemoteSqlExecutionManager.Execute(selected, plan.Files.Select(f => f.Name).ToArray(), settings, remote,
                    configuration.ConfigurationPath, root, _ => false, log, state.SqlConfigurationHash, prepared));
            mutation(); ExecutePrepared(state, operations, Save);
            return (state.Result.State == "pending" ? "pending" : state.Result.State == "succeeded" ? "succeeded" : "failed", state.Result.Message);
        }
        catch
        {
            RecordFailure(state);
            Save(); throw;
        }
    }

    internal static void ExecutePrepared(ManualSqlState state, ManualSqlOperations operations, Action save)
    {
        AssertReady(state);
        state.Phase = "upload"; state.Result.State = "executing"; state.Result.Message = "正在向独立脚本目录上传；本次不执行同步数据库备份。"; save();
        var upload = operations.Upload();
        if (!upload.Success || upload.Pending || string.IsNullOrWhiteSpace(upload.RemoteRunDirectory))
        { state.Phase = "complete"; state.Result.State = "failed"; state.Result.Message = "脚本上传未确认成功，手动 SQL 未发送；请保留文件上传记录。"; save(); return; }
        state.Phase = "sql"; state.Result.Message = "脚本校验完成，准备一次 SQL 执行请求。"; save();
        var result = operations.Execute(upload.RemoteRunDirectory, ticket => { state.SqlTicket = ticket; save(); });
        ApplySql(state, result); save();
    }

    internal static void AssertReady(ManualSqlState state, DateTimeOffset? createdAt = null)
    {
        if (state.ExecutionPolicy != ExecutionPolicy)
            throw new InvalidOperationException("手动 SQL 备份策略已更新，请重新预检；不执行旧预检任务。");
        if (state.Phase != "ready" || state.Result.State != "ready" || state.BackupTicket == null || state.SqlTicket != null ||
            createdAt.HasValue && DateTimeOffset.UtcNow - createdAt.Value > TimeSpan.FromMinutes(15))
            throw new InvalidOperationException("预检已过期或该任务曾经执行，请重新预检；不重发旧 SQL。");
    }

    internal static void QueryOriginal(ManualSqlState state, bool executionPending,
        Func<RemoteSqlExecutionResult> querySql, Func<DatabaseUpgradeResult> queryBackup)
    {
        // 先识别原执行票据；升级策略不能让旧 Pending 进入新的执行链。
        if (state.SqlTicket != null) ApplySql(state, querySql());
        else if (state.Phase == "backup" && state.BackupTicket != null)
        {
            var backup = queryBackup();
            state.Result.State = backup.Pending ? "pending" : "failed";
            state.Result.Message = backup.Pending ? "数据库备份结果仍待确认；没有重发 SQL。" : "原备份已核查，手动 SQL 尚未发送。请建立新预检任务。";
        }
        else if (state.Phase == "ready" && state.ExecutionPolicy != ExecutionPolicy)
        { state.Result.State = "failed"; state.Result.Message = "手动 SQL 备份策略已更新，请重新预检；不执行旧预检任务。"; }
        else if (state.Phase != "complete" && (state.Phase != "ready" || executionPending))
        { state.Result.State = "failed"; state.Result.Message = "原记录确认尚未发送手动 SQL，请建立新预检任务；没有重发。"; }
    }

    internal static void RecordFailure(ManualSqlState state)
    {
        // SQL 可能已结束但最后一份结果保存失败；保留原票据查询，不能变回可执行状态。
        if (state.SqlTicket != null || state.Phase is "backup" or "sql")
        { state.Result.State = "pending"; state.Result.Message = "SQL 或历史备份请求结果待确认，请查询原任务，不要重新执行。"; }
        else if (state.Phase == "ready" && state.ExecutionPolicy != ExecutionPolicy)
        { state.Result.State = "failed"; state.Result.Message = "手动 SQL 备份策略已更新，请重新预检；不执行旧预检任务。"; }
        else
        { state.Result.State = "failed"; state.Result.Message = state.Phase == "preflight" ? "预检未通过，未执行 SQL；请核对执行端环境登记、服务器 sqlcmd 配置及权限。" : "本次手动 SQL 尚未发送，操作已停止；请核查原任务。"; }
    }

    internal static void ApplySql(ManualSqlState state, RemoteSqlExecutionResult result)
    {
        state.Result.State = result.Pending ? "pending" : result.Success ? "succeeded" : "failed";
        state.Result.Message = result.Message;
        state.Result.Files = state.Result.Files.Select(f => { var r = result.Files.SingleOrDefault(v => v.RelativePath == f.Name); return r == null ? f : f with { State = r.State, Message = r.Message }; }).ToList();
        if (!result.Pending) state.Phase = "complete";
    }
    internal static BackendReleaseEnvironment ReadEnvironment(string stateDirectory, ManualSqlPlan plan)
    {
        var preferred = Path.Combine(stateDirectory, "manual-sql.json");
        var path = File.Exists(preferred) ? preferred : Path.Combine(stateDirectory, "backend-release.json"); BackendReleaseRunner.AssertNoLinks(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 65536) throw new InvalidDataException("请先在 Agent 状态目录登记手动 SQL 环境。");
        var items = JsonSerializer.Deserialize<List<BackendReleaseEnvironment>>(File.ReadAllBytes(path), Program.Json) ?? throw new InvalidDataException();
        var matches = items.Where(v => v.GroupId == plan.GroupId && v.SqlServiceId == plan.ServiceId && v.Database != null)
            .GroupBy(v => JsonSerializer.Serialize(v.Database, Program.Json)).Select(g => g.First()).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("所选服务缺少唯一的数据库身份登记；请核对分组与 SQL 连接服务。");
        BackendReleaseRunner.ValidateDevDatabase(matches[0].Database);
        return matches[0];
    }
    private static string EnvironmentHash(BackendReleaseEnvironment environment) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(environment.Database, Program.Json)));
    internal static RemotePublishSettings SqlSettings(RemotePublishSettings original, string planId)
    {
        if (!Guid.TryParseExact(planId, "D", out _)) throw new InvalidDataException();
        var settings = original.Copy(); var target = Path.GetFullPath(original.RemoteDirectory).TrimEnd('\\', '/');
        var folder = "." + Path.GetFileName(target) + ".ads-manual-sql";
        settings.RemoteDirectory = Path.Combine(Path.GetDirectoryName(target)!, folder, planId);
        settings.SftpParentDirectory = (original.SftpParentDirectory.TrimEnd('/', '\\') + "/" + folder).Replace('\\', '/');
        settings.Kind = PublishKind.StaticFiles; settings.DllPath = ""; settings.Arguments = ""; settings.HealthCheckUrl = "";
        settings.InitialProcessId = 0; settings.InitialProcessCreatedUtc = ""; settings.BuildBeforePublish = false; settings.FrontendBuildCommand = "";
        return settings;
    }
    private static void WriteNew(string path, byte[] bytes)
    {
        BackendReleaseRunner.AssertNoLinks(path);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); file.Write(bytes); file.Flush(true);
    }
}
