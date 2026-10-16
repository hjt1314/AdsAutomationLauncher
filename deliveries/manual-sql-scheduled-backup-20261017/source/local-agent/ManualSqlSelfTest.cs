using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsLauncher.LocalAgent;

internal static class ManualSqlSelfTest
{
    internal static void Run(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var id = Guid.NewGuid().ToString();
        var bytes = Encoding.UTF8.GetBytes("SELECT 1;\nGO\nSELECT 2;");
        var file = new ManualSqlFile("sql/first.sql", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), bytes.Length, Convert.ToBase64String(bytes));
        var plan = new ManualSqlPlan { Version = 1, Id = id, GroupId = "dev", ServiceId = "api", Revision = new string('a', 64), CreatedAt = DateTimeOffset.UtcNow, Files = new() { file } };
        AgentJob Job(ManualSqlPlan value)
        {
            var raw = JsonSerializer.SerializeToElement(value, Program.Json);
            return new(Guid.NewGuid().ToString(), "api", "sql-preflight", plan.Revision,
                JsonSerializer.SerializeToElement(new { planId = id, planHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw.GetRawText()))).ToLowerInvariant() }), DateTimeOffset.UtcNow.AddMinutes(2));
        }
        void Validate(ManualSqlPlan value) { var job = Job(value); value.Validate(job, JsonSerializer.SerializeToElement(value, Program.Json)); }
        Validate(plan);check(true, "Manual SQL plan binds original UTF-8 bytes, ordered paths and revision");
        var job = Job(plan);AgentRunner.ValidateEnvelope(job);check(true, "SQL job accepts only immutable plan identity");
        reject(() => AgentRunner.ValidateEnvelope(job with { Arguments = JsonSerializer.SerializeToElement(new { planId = id, planHash = new string('b', 64), password = "forbidden" }) }), "SQL jobs reject credentials and extra browser fields");
        plan.Files = new() { file with { Name = "../escape.sql" } };reject(() => Validate(plan), "SQL source cannot escape cache root");
        plan.Files = new() { file with { Name = "runner.ps1" } };reject(() => Validate(plan), "Only SQL files reach execution");
        plan.Files = new() { file, file with { Name = "SQL/FIRST.SQL" } };reject(() => Validate(plan), "Case-folded duplicate SQL paths rejected");
        plan.Files = new() { file with { Sha256 = new string('0', 64) } };reject(() => Validate(plan), "Changed SQL bytes rejected before upload");
        plan.Files = new() { file with { Bytes = bytes.Length + 1 } };reject(() => Validate(plan), "SQL byte count must match selected file");
        plan.Files = new() { file };plan.Source = new("git", "fixture/repo", "dev", new string('b', 40));reject(() => Validate(plan), "Git SQL source only accepts fixed main");
        plan.Source = new("upload", "", "", "");plan.GroupId = "all";reject(() => Validate(plan), "SQL cannot target all environments");plan.GroupId = "dev";
        plan.Validate(job, JsonSerializer.SerializeToElement(plan, Program.Json));check(true, "Restored original plan remains valid");

        var envRoot = Path.Combine(root, "dev-database-policy");Directory.CreateDirectory(envRoot);
        var database = new DatabaseUpgradeConfiguration(@"C:ixture-config\sql.json", "Fixture\\SQL", "EDY_DEV", @"C:ixture-backups");
        var environment = new BackendReleaseEnvironment { GroupId = plan.GroupId, Repository = "fixture/backend", SqlServiceId = plan.ServiceId, Database = database };
        void Register() => File.WriteAllBytes(Path.Combine(envRoot, "backend-release.json"), JsonSerializer.SerializeToUtf8Bytes(new[] { environment }, Program.Json));
        var backend = new BackendReleasePlan { GroupId = plan.GroupId, Repository = environment.Repository };
        Register();check(ManualSqlRunner.ReadEnvironment(envRoot, plan).Database!.ExpectedDatabase == "EDY_DEV", "Manual SQL accepts only registered EDY_DEV");
        check(BackendReleaseRunner.ReadEnvironment(envRoot, backend).Database!.ExpectedDatabase == "EDY_DEV", "One-click release shares approved DEV database identity");
        foreach (var wrong in new[] { "master", "EDY_PROD", "edy_dev", "EDY_DEV ", "" })
        {
            environment.Database = database with { ExpectedDatabase = wrong };Register();
            reject(() => ManualSqlRunner.ReadEnvironment(envRoot, plan), "Manual SQL rejects a different database: " + wrong);
            reject(() => BackendReleaseRunner.ReadEnvironment(envRoot, backend), "One-click SQL rejects a different database: " + wrong);
        }
        environment.Database = database;Register();
        var original = new RemotePublishSettings { RemoteDirectory = @"C:\fixture\Api", SftpParentDirectory = "/fixture", DllPath = "Api.dll", Arguments = "keep", BuildBeforePublish = true };
        var settings = ManualSqlRunner.SqlSettings(original, id);
        check(settings.RemoteDirectory == Path.Combine(@"C:\fixture\.Api.ads-manual-sql", id), "Manual SQL uses a separate per-plan upload directory");
        check(settings.SftpParentDirectory == "/fixture/.Api.ads-manual-sql" && settings.Kind == PublishKind.StaticFiles && settings.DllPath == "", "Manual SFTP routing cannot inherit code launch behavior");
        check(original.RemoteDirectory == @"C:\fixture\Api" && original.DllPath == "Api.dll" && original.BuildBeforePublish, "Manual upload never changes saved application target");
        var backupTicket = new PreparedDatabaseUpgrade("fixture-backup", @"C:\fixture\preflight", "runner", "request", "connection", id, "plan", "database");
        ManualSqlState State() => new() { Result = new() { PlanId = id, State = "ready", Files = new() { new(file.Name, "NotStarted", "") } },
            Phase = "ready", ExecutionPolicy = ManualSqlRunner.ExecutionPolicy, BackupTicket = backupTicket };
        var state = State(); var events = new List<string>();
        ManualSqlRunner.AssertReady(state, DateTimeOffset.UtcNow); check(true, "Current policy accepts a fresh successful preflight");
        reject(() => ManualSqlRunner.AssertReady(state, DateTimeOffset.UtcNow.AddMinutes(-16)), "Expired SQL preflight still rejects execution");
        var legacy = JsonSerializer.Deserialize<ManualSqlState>("{\"phase\":\"ready\",\"result\":{\"state\":\"ready\"}}", Program.Json)!;
        reject(() => ManualSqlRunner.AssertReady(legacy), "Ready records without a policy require a new preflight");
        ManualSqlRunner.RecordFailure(legacy);
        check(legacy.Result.State == "failed" && legacy.Result.Message.Contains("重新预检", StringComparison.Ordinal), "Old-ready execution failure retains the re-preflight instruction");
        state.ExecutionPolicy = "future-policy"; reject(() => ManualSqlRunner.AssertReady(state), "A different policy cannot reuse a ready record");
        state = State();
        var restored = JsonSerializer.Deserialize<ManualSqlState>(JsonSerializer.Serialize(state, Program.Json), Program.Json)!;
        check(restored.ExecutionPolicy == ManualSqlRunner.ExecutionPolicy && restored.BackupTicket == backupTicket, "Policy and preflight receipt survive persisted state round trip");
        var ticket = new RemoteSqlExecutionTicket { RequestId = Guid.NewGuid().ToString("N") };
        state.SqlTicket = ticket; reject(() => ManualSqlRunner.AssertReady(state), "An existing SQL ticket prevents another execution even if phase says ready");
        state = State();
        var operations = new ManualSqlOperations(
            () => { events.Add("upload"); return new() { Success = true, RemoteRunDirectory = @"C:\fixture\staged" }; },
            (_, prepared) => { prepared(ticket); events.Add("sql"); return new() { Success = true, State = "Succeeded", Message = "done", Files = new() { new() { RelativePath = file.Name, State = "Succeeded" } } }; });
        ManualSqlRunner.ExecutePrepared(state, operations, () => events.Add("save:" + state.Phase + (state.SqlTicket != null ? ":ticket" : "")));
        check(events[0] == "save:upload" && events[1] == "upload" && !events.Any(e => e.Contains("backup", StringComparison.Ordinal)), "Manual execution uploads directly after saving intent without a backup stage");
        check(events.IndexOf("save:sql:ticket") < events.IndexOf("sql"), "Original SQL ticket is saved before actual SQL send");
        check(state.Result.State == "succeeded" && state.Phase == "complete" && state.Result.Files[0].State == "Succeeded", "Known SQL completion preserves per-file status");
        reject(() => ManualSqlRunner.ExecutePrepared(state, operations, () => { }), "A completed SQL task cannot send again");
        var forbidden = 0;
        foreach (var failedUpload in new[] { new RemotePublishResult(), new RemotePublishResult { Pending = true }, new RemotePublishResult { Success = true } })
        {
            state = State(); ManualSqlRunner.ExecutePrepared(state, operations with { Upload = () => failedUpload, Execute = (_, _) => { forbidden++; throw new Exception(); } }, () => { });
            check(state.Result.State == "failed" && forbidden == 0 && state.SqlTicket == null, "Failed, unknown or unlocated upload never sends SQL");
        }
        state = State(); var uploads = 0;
        reject(() => ManualSqlRunner.ExecutePrepared(state, operations with { Upload = () => { uploads++; return new(); } }, () => throw new IOException("fixture intent failure")), "Upload does not start unless its intent is persisted");
        check(uploads == 0, "An unsaved upload intent has no remote effect");
        state = State(); var sqlSent = 0;
        var counted = operations with { Execute = (_, prepared) => { prepared(ticket); sqlSent++; return new() { Success = true, State = "Succeeded", Message = "done" }; } };
        reject(() => ManualSqlRunner.ExecutePrepared(state, counted, () => { if (state.Phase == "sql") throw new IOException("fixture intent failure"); }), "SQL request does not start unless its intent is persisted");
        check(sqlSent == 0, "SQL intent storage failure precedes any execute call");
        ManualSqlRunner.RecordFailure(state); check(state.Result.State == "pending" && state.Phase == "sql", "Uncertain SQL intent stays non-replayable");
        reject(() => ManualSqlRunner.ExecutePrepared(state, counted, () => { }), "An uncertain intent cannot return to execution");
        state = State();
        reject(() => ManualSqlRunner.ExecutePrepared(state, counted, () => { if (state.SqlTicket != null) throw new IOException("fixture receipt failure"); }), "SQL is not sent when prepared ticket cannot persist");
        check(sqlSent == 0, "Ticket storage failure precedes SQL effect");
        ManualSqlRunner.RecordFailure(state); check(state.Result.State == "pending" && state.SqlTicket == ticket, "Failed receipt save keeps the original request identity");
        reject(() => ManualSqlRunner.ExecutePrepared(state, counted, () => { }), "A failed receipt save cannot cause a second execute call");

        state = State(); var receipts = Path.Combine(root, "manual-sql-final-save"); Directory.CreateDirectory(receipts); var saved = new List<string>();
        reject(() => ManualSqlRunner.ExecutePrepared(state, counted, () =>
        {
            if (state.Phase == "complete") throw new IOException("fixture final result failure");
            var path = Path.Combine(receipts, saved.Count.ToString("D8") + ".json");
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(stream, state, Program.Json); stream.Flush(true); saved.Add(path);
        }), "A final result save failure does not repeat the executed SQL");
        ManualSqlRunner.RecordFailure(state);
        check(sqlSent == 1 && state.Result.State == "pending" && state.SqlTicket == ticket, "Completed SQL with an unsaved result requires original-ticket query");
        restored = JsonSerializer.Deserialize<ManualSqlState>(File.ReadAllBytes(saved[^1]), Program.Json)!;
        check(restored.Phase == "sql" && restored.SqlTicket!.RequestId == ticket.RequestId, "Restart reloads the persisted pre-send ticket when final save failed");
        reject(() => ManualSqlRunner.ExecutePrepared(restored, counted, () => { }), "Restart cannot resend after final result storage failure");
        ManualSqlRunner.QueryOriginal(restored, true, () => new() { Success = true, State = "Succeeded", Message = "queried original" }, () => throw new Exception("backup query forbidden"));
        check(restored.Result.State == "succeeded" && restored.Phase == "complete" && sqlSent == 1, "Original query resolves a result save failure without resending SQL");

        foreach (var backupState in new[] { "Pending", "Succeeded", "Failed" })
        {
            legacy = State(); legacy.ExecutionPolicy = ""; legacy.Phase = "backup"; legacy.Result.State = "pending"; var queries = 0;
            ManualSqlRunner.QueryOriginal(legacy, true, () => throw new Exception("SQL forbidden"), () => { queries++; return new(backupState, "fixture", "fixture-backup"); });
            check(queries == 1 && legacy.Result.State == (backupState == "Pending" ? "pending" : "failed") && legacy.SqlTicket == null, "Historical backup " + backupState + " only queries its original receipt");
            reject(() => ManualSqlRunner.ExecutePrepared(legacy, counted, () => { }), "Historical backup cannot become a new-policy execute");
        }
        legacy = State(); legacy.ExecutionPolicy = "";
        ManualSqlRunner.QueryOriginal(legacy, false, () => throw new Exception("SQL forbidden"), () => throw new Exception("backup forbidden"));
        check(legacy.Result.State == "failed" && legacy.Result.Message.Contains("重新预检", StringComparison.Ordinal), "Query explains why an old ready preflight must be renewed");
        legacy = State(); legacy.ExecutionPolicy = ""; legacy.Phase = "sql"; legacy.SqlTicket = ticket;
        ManualSqlRunner.QueryOriginal(legacy, true, () => new() { Pending = true, Message = "unknown" }, () => throw new Exception("backup forbidden"));
        check(legacy.Result.State == "pending" && legacy.SqlTicket == ticket, "Historical pending SQL retains its original ticket despite policy change");
        ManualSqlRunner.QueryOriginal(legacy, true, () => new() { Success = true, State = "Succeeded", Message = "done" }, () => throw new Exception("backup forbidden"));
        check(legacy.Result.State == "succeeded" && legacy.Phase == "complete", "Historical SQL completion remains queryable under the new policy");
        ManualSqlRunner.QueryOriginal(legacy, false, () => new() { Success = true, State = "Succeeded", Message = "done" }, () => throw new Exception("backup forbidden"));
        check(legacy.Result.State == "succeeded", "Historical successful SQL stays successful when queried again");
        state = State(); ManualSqlRunner.ExecutePrepared(state, operations with { Execute = (_, prepared) => { prepared(ticket); return new() { Pending = true, Message = "unknown" }; } }, () => { });
        check(state.Result.State == "pending" && state.Phase == "sql" && state.SqlTicket == ticket, "Uncertain SQL keeps original identity and pending state");
        var journal = new JobJournal(Path.Combine(root, "manual-sql-journal"));
        var executed = job with { Action = "sql-execute" };journal.TryBegin(executed);journal.UpdateOutput(executed.Id, new(JsonSerializer.Serialize(state.Result, Program.Json), DateTimeOffset.UtcNow));journal.Complete(executed.Id, "pending", "fixture", null);
        check(journal.ManualExecutionPending(id) && journal.Snapshot()[0].Update.Output != null, "Pending receipt preserves structured SQL output");
        journal.ResolveManualPending(id, state.Result);check(journal.HasPending, "Unproven query cannot clear SQL pending");
        var interruptedQuery = job with { Id = Guid.NewGuid().ToString(), Action = "sql-query" };journal.TryBegin(interruptedQuery);journal.Complete(interruptedQuery.Id, "pending", "fixture query interruption", null);
        state.Result.State = "succeeded";journal.ResolveManualPending(id, state.Result);check(!journal.HasPending && journal.Snapshot()[0].Update.Status == "succeeded", "Proven original query resolves pending receipt without execution");
        check(journal.Snapshot().Single(r => r.Job.Id == interruptedQuery.Id).Update.Status == "succeeded", "Query recovery clears an interrupted query receipt");
        var replay = new JobJournal(Path.Combine(root, "manual-sql-journal"));check(!replay.HasPending, "SQL query resolution survives Agent restart");
    }
}
