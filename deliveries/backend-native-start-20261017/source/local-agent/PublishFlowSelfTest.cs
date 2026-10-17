using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsLauncher.LocalAgent;

internal static class PublishFlowSelfTest
{
    internal static int RunBuilds(string nodePath)
    {
        var root = Path.Combine(Path.GetTempPath(), "AdsLauncher-ActualBuilds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var checks = 0;
        try
        {
            for (var round = 1; round <= 2; round++)
                BuildWorkspaceArchiveSelfTest.RunBuilds(Path.Combine(root, "round-" + round), nodePath, (passed, name) =>
                {
                    if (!passed) throw new InvalidOperationException(name);
                    checks++; Console.WriteLine("PASS: " + name);
                });
            Console.WriteLine($"BUILD-FLOW PASS: {checks} checks; fixtures retained at {root}");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); Console.Error.WriteLine("Fixtures retained at: " + root); return 1; }
    }

    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "AdsLauncher-PublishFlow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
            checks++;
            Console.WriteLine("PASS: " + name);
        }
        void Reject(Action action, string name)
        {
            try { action(); } catch { checks++; Console.WriteLine("PASS: " + name); return; }
            throw new InvalidOperationException(name);
        }
        try
        {
            NativeWorkerChecks(root, Check);
            JournalChecks(root, Check, Reject);
            PublishCancellationSelfTest.Run(root, Check, Reject);
            ArchiveChecks(root, Check);
            Console.WriteLine($"PUBLISH-FLOW PASS: {checks} checks; only isolated local fixtures used.");
            Console.WriteLine("Recoverable fixtures: " + root);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine("Recoverable fixtures: " + root);
            return 1;
        }
    }

    private static void NativeWorkerChecks(string root, Action<bool, string> check)
    {
        var directory = Path.Combine(root, "native-worker 中文 fixtures");
        Directory.CreateDirectory(directory);
        var normal = Path.Combine(directory, "normal launch");
        Directory.CreateDirectory(normal);
        File.WriteAllText(Path.Combine(normal, "deploy.ps1"), """
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            [IO.File]::AppendAllText((Join-Path $PSScriptRoot 'executions.txt'),'started' + [Environment]::NewLine)
            $limit=[DateTime]::UtcNow.AddSeconds(45)
            while(!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'release.txt'))){
                if([DateTime]::UtcNow-ge$limit){throw 'Fixture release timeout'}
                Start-Sleep -Milliseconds 50
            }
            [Console]::WriteLine('中文标准输出')
            [Console]::Error.WriteLine('中文错误输出')
            $process=[Diagnostics.Process]::GetCurrentProcess()
            $receipt=@{State='Succeeded';WorkerPid=$PID;WorkerCreatedUtc=$process.StartTime.ToUniversalTime().ToString('o');WorkingDirectory=[IO.Directory]::GetCurrentDirectory();CompletedUtc=[DateTime]::UtcNow.ToString('o')}
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'status.json'),($receipt|ConvertTo-Json -Compress),[Text.UTF8Encoding]::new($false))
            """, new UTF8Encoding(true));
        var launched = RunNativeLauncher(normal);
        check(launched.ExitCode == 0 && LaunchState(launched.Output, normal) == "Committed",
            "actual backend launcher commits one captured worker with spaced Chinese paths");
        using var launch = JsonDocument.Parse(launched.Output.Trim());
        var workerPid = launch.RootElement.GetProperty("WorkerPid").GetInt32();
        var workerCreated = launch.RootElement.GetProperty("WorkerCreatedUtc").GetString();
        check(workerPid > 0 && DateTimeOffset.TryParse(workerCreated, out _) && !File.Exists(Path.Combine(normal, "status.json")),
            "launcher returns a persisted worker identity before its isolated work completes");
        var runningProbe = RunPowerShellFixture(normal, (string)InvokePublishMethod("BuildBackendWorkerProbeScript", normal, workerPid, workerCreated!)!);
        check(runningProbe.ExitCode == 0 && InvokePublishMethod("ParseBackendWorkerProbe", runningProbe.Output, normal, workerPid, workerCreated!) == null,
            "an exact live worker probe continues the original task instead of declaring early exit");
        File.WriteAllText(Path.Combine(normal, "release.txt"), "parent launcher has exited");
        using var receipt = WaitForJson(Path.Combine(normal, "status.json"));
        check(receipt.RootElement.GetProperty("WorkerPid").GetInt32() == workerPid &&
            receipt.RootElement.GetProperty("WorkerCreatedUtc").GetString() == workerCreated &&
            DateTimeOffset.Parse(receipt.RootElement.GetProperty("CompletedUtc").GetString()!) > launched.ExitedUtc,
            "captured worker completes after its launching PowerShell exits");
        check(string.Equals(receipt.RootElement.GetProperty("WorkingDirectory").GetString(), normal, StringComparison.OrdinalIgnoreCase),
            "captured worker keeps the exact isolated run directory");
        var logs = Path.Combine(normal, "worker-startup");
        WaitForExit(workerPid);
        check(File.ReadAllText(Path.Combine(logs, "stdout.log"), Encoding.UTF8).Contains("中文标准输出") &&
            File.ReadAllText(Path.Combine(logs, "stderr.log"), Encoding.UTF8).Contains("中文错误输出"),
            "native worker preserves both Chinese console streams after parent exit");
        check(LaunchState("", normal) == "Pending", "lost commit response remains pending despite an independently completed worker");
        check(LaunchState("not-json", normal) == "Pending" && LaunchState(launched.Output, directory) == "Pending",
            "malformed or another-run launch responses cannot authorize a retry");
        var incomplete = new Dictionary<string, object?>
        {
            ["State"] = "Failed", ["RunDirectory"] = normal, ["LogDirectory"] = logs,
            ["WorkerPid"] = 0, ["WorkerCreatedUtc"] = "", ["Message"] = "isolated pre-commit failure"
        };
        var missingCommit = JsonSerializer.Serialize(incomplete);
        incomplete.Remove("WorkerCreatedUtc");
        incomplete["CommitAttempted"] = false;
        check(LaunchState(missingCommit, normal) == "Pending" && LaunchState(JsonSerializer.Serialize(incomplete), normal) == "Pending",
            "incomplete failed receipts cannot use default values to claim safe pre-commit failure");
        var tooLong = false;
        try { InvokePublishMethod("BuildWorkerLaunchScript", PublishKind.DotNet, "C:\\" + new string('x', 5000)); }
        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { tooLong = true; }
        check(tooLong, "oversized backend SSH startup command is rejected before a process can be requested");
        var repeated = RunNativeLauncher(normal);
        check(LaunchState(repeated.Output, normal) != "Committed" && File.ReadAllLines(Path.Combine(normal, "executions.txt")).Length == 1,
            "a repeated original launch refuses its existing claim without executing the worker twice");
        PrepareWithoutCommit(directory, check);
        EarlyWorkerExit(directory, check);
        NativeWorkerCancellation(directory, check);
    }

    private static void EarlyWorkerExit(string directory, Action<bool, string> check)
    {
        var run = Path.Combine(directory, "early exit");
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "deploy.ps1"), """
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            [IO.File]::AppendAllText((Join-Path $PSScriptRoot 'executions.txt'),'started' + [Environment]::NewLine)
            [Console]::Error.WriteLine('首份状态前退出')
            exit 9
            """, new UTF8Encoding(true));
        var launched = RunNativeLauncher(run);
        check(launched.ExitCode == 0 && LaunchState(launched.Output, run) == "Committed",
            "native startup acknowledgement never claims that the publish worker succeeded");
        using var receipt = JsonDocument.Parse(launched.Output.Trim());
        var pid = receipt.RootElement.GetProperty("WorkerPid").GetInt32();
        var created = receipt.RootElement.GetProperty("WorkerCreatedUtc").GetString()!;
        WaitForExit(pid);
        var claim = File.ReadAllBytes(Path.Combine(run, "worker-startup", "claim.json"));
        for (var query = 0; query < 2; query++)
        {
            var probe = RunPowerShellFixture(run, (string)InvokePublishMethod("BuildBackendWorkerProbeScript", run, pid, created)!);
            var result = (RemotePublishResult?)InvokePublishMethod("ParseBackendWorkerProbe", probe.Output, run, pid, created);
            check(probe.ExitCode == 0 && result is { Pending: true, Success: false, Cancelled: false } &&
                result.Message.Contains("worker-startup", StringComparison.Ordinal),
                "original worker query " + query + " reports early exit as pending with retained startup logs");
        }
        check(!File.Exists(Path.Combine(run, "status.json")) && File.ReadAllLines(Path.Combine(run, "executions.txt")).Length == 1 &&
            claim.SequenceEqual(File.ReadAllBytes(Path.Combine(run, "worker-startup", "claim.json"))),
            "queries of an exited original worker neither fabricate status nor relaunch it");
        check(File.ReadAllText(Path.Combine(run, "worker-startup", "stderr.log"), Encoding.UTF8).Contains("首份状态前退出"),
            "pre-status native worker failure remains available in its actual stderr file");
        var unknown = (RemotePublishResult?)InvokePublishMethod("ParseBackendWorkerProbe", "", run, pid, created);
        var mismatched = (RemotePublishResult?)InvokePublishMethod("ParseBackendWorkerProbe", "{}", run, pid, created);
        check(unknown is { Pending: true, Success: false } && mismatched is { Pending: true, Success: false },
            "lost or incomplete identity probe responses remain pending");
    }

    private static void NativeWorkerCancellation(string directory, Action<bool, string> check)
    {
        var root = Path.Combine(directory, "cancelled native worker");
        var target = Path.Combine(root, "target");
        var run = Path.Combine(root, ".target.ads-publish", "fixture");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(run);
        var retained = Path.Combine(target, "retained.txt");
        File.WriteAllText(retained, "original isolated bytes");
        const string key = "native-fixture-only-key";
        File.WriteAllText(Path.Combine(run, "request.json"), JsonSerializer.Serialize(new
        {
            RemoteDirectory = target, Backend = false, RestartOnly = false, CancellationKey = key,
            ExpectedPackageHash = new string('a', 64), Files = Array.Empty<object>()
        }));
        File.WriteAllText(Path.Combine(run, "cancel-request.json"), JsonSerializer.Serialize(new { CancellationKey = key }));
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var helpers = (string)typeof(RemotePublishManager).GetField("PathHelpers", flags)!.GetRawConstantValue()!;
        var worker = (string)typeof(RemotePublishManager).GetField("WorkerScript", flags)!.GetRawConstantValue()!;
        File.WriteAllText(Path.Combine(run, "deploy.ps1"), helpers + RemoteProcessLogging.Script + worker, new UTF8Encoding(true));
        var launched = RunNativeLauncher(run);
        check(launched.ExitCode == 0 && LaunchState(launched.Output, run) == "Committed",
            "actual native launcher starts the unchanged cooperative-cancellation worker");
        using var identity = JsonDocument.Parse(launched.Output.Trim());
        WaitForExit(identity.RootElement.GetProperty("WorkerPid").GetInt32());
        using var state = WaitForJson(Path.Combine(run, "status.json"));
        check(state.RootElement.GetProperty("State").GetString() == "Failed" && state.RootElement.GetProperty("Cancelled").GetBoolean() &&
            state.RootElement.GetProperty("WorkerPid").GetInt32() == identity.RootElement.GetProperty("WorkerPid").GetInt32() &&
            state.RootElement.GetProperty("WorkerCreatedUtc").GetString() == identity.RootElement.GetProperty("WorkerCreatedUtc").GetString(),
            "native worker preserves matching cancellation identity and a confirmed terminal receipt");
        check(File.ReadAllText(retained) == "original isolated bytes" && !Directory.Exists(Path.Combine(run, "backup")),
            "pre-write native cancellation leaves the isolated target and backup boundary unchanged");
    }

    private static void PrepareWithoutCommit(string directory, Action<bool, string> check)
    {
        var root = Path.Combine(directory, "prepared only");
        Directory.CreateDirectory(root);
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        var worker = Path.Combine(root, "never-run.ps1");
        File.WriteAllText(worker, "[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'executed.txt'),'unexpected')", new UTF8Encoding(true));
        var script = RemoteProcessLogging.Script + "\nInitialize-CapturedLaunch\n" +
            "$exe=Join-Path $env:SystemRoot 'System32\\WindowsPowerShell\\v1.0\\powershell.exe'\n" +
            "$command='\"'+$exe+'\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"'+" + PsLiteral(worker) + "+'\"'\n" +
            "$launch=[AdsLauncher.CapturedLaunch]::Prepare($exe,$command," + PsLiteral(root) + "," + PsLiteral(logs) + ")\n" +
            "try{$idValue=$launch.ProcessId;[IO.File]::WriteAllText(" + PsLiteral(Path.Combine(root, "pid.txt")) + ",[string]$idValue)}finally{$launch.Dispose()}\n" +
            "if(Get-Process -Id $idValue -ErrorAction SilentlyContinue){throw 'Prepared child survived Dispose'}\n";
        var result = RunPowerShellFixture(root, script);
        check(result.ExitCode == 0 && int.TryParse(File.ReadAllText(Path.Combine(root, "pid.txt")), out var pid) && pid > 0 &&
            !File.Exists(Path.Combine(root, "executed.txt")), "disposing a real prepared worker before Commit prevents all worker execution");
        check(new FileInfo(Path.Combine(logs, "stdout.log")).Length == 0 && new FileInfo(Path.Combine(logs, "stderr.log")).Length == 0,
            "uncommitted native launch retains empty capture files and no orphan process");
    }

    private static (int ExitCode, string Output, string Error, DateTimeOffset ExitedUtc) RunNativeLauncher(string directory)
    {
        var helper = (string)InvokePublishMethod("BuildBackendWorkerLaunchScript", directory)!;
        var filename = Path.Combine(directory, "launch-worker.ps1");
        if (!File.Exists(filename)) File.WriteAllText(filename, helper, new UTF8Encoding(true));
        else if (File.ReadAllText(filename) != helper) throw new InvalidDataException("Existing isolated launch helper changed");
        var entry = (string)InvokePublishMethod("BuildWorkerLaunchScript", PublishKind.DotNet, directory)!;
        return RunPowerShellFixture(directory, entry);
    }

    private static string LaunchState(string output, string directory)
    {
        var result = InvokePublishMethod("ParseBackendWorkerLaunch", output, directory)!;
        return (string)result.GetType().GetProperty("State", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(result)!;
    }

    private static object? InvokePublishMethod(string name, params object[] values)
        => typeof(RemotePublishManager).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, values);

    private static (int ExitCode, string Output, string Error, DateTimeOffset ExitedUtc) RunPowerShellFixture(string directory, string script)
    {
        var filename = Path.Combine(directory, "parent-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(filename, "$ErrorActionPreference='Stop'\n$ProgressPreference='SilentlyContinue'\n[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)\n" + script, new UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", filename }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("PowerShell fixture did not start");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000)) { process.Kill(entireProcessTree: true); throw new TimeoutException("PowerShell launch fixture timed out; isolated files retained at " + directory); }
        return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult(), DateTimeOffset.UtcNow);
    }

    private static JsonDocument WaitForJson(string filename)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            try { if (File.Exists(filename)) return JsonDocument.Parse(File.ReadAllText(filename)); }
            catch (JsonException) { }
            Thread.Sleep(50);
        }
        throw new TimeoutException("Isolated worker receipt missing: " + filename);
    }

    private static void WaitForExit(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.WaitForExit(30000)) throw new TimeoutException("Isolated native worker did not exit: " + pid);
        }
        catch (ArgumentException) { }
    }

    private static string PsLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    private static void JournalChecks(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var directory = Path.Combine(root, "journal");
        var journal = new JobJournal(directory);
        AgentJob Job(string id) => new(id, "fixture", "git-publish", new string('a', 64),
            JsonSerializer.SerializeToElement(new { }), DateTimeOffset.UtcNow.AddHours(1));
        var job = Job("cancel-running");
        journal.TryBegin(job);
        var request = new PublishCancelRequest(job.Id, Guid.NewGuid().ToString(), DateTimeOffset.UtcNow, "fixture");
        check(journal.RequestCancellation(request), "active cancellation is persisted before signalling execution");
        journal.StartProgress(job.Id);
        journal.PublishStage(job.Id, "dependencies");
        check(journal.Snapshot().Single().Update.Output?.CancelResult?.State == "unconfirmed", "progress initialization preserves cancellation request");
        journal.Complete(job.Id, "failed", "confirmed stopped", null, cancelled: true);
        var finished = journal.Snapshot().Single();
        check(finished.Update.Output?.CancelResult is { Confirmed: true, State: "cancelled", Stage: "dependencies" },
            "only confirmed stop produces cancelled terminal receipt");
        journal.Complete(job.Id, "succeeded", "late result", null);
        check(journal.Snapshot().Single().Update.Status == "failed", "late completion cannot overwrite a terminal receipt");
        check(!journal.RequestCancellation(request), "repeated cancellation is idempotent");
        var completed = Job("natural-failure");
        journal.TryBegin(completed); journal.Complete(completed.Id, "failed", "build failed", null);
        journal.RequestCancellation(request with { JobId = completed.Id, RequestId = Guid.NewGuid().ToString() });
        check(journal.Snapshot().Single(x => x.Job.Id == completed.Id).Update.Output?.CancelResult?.State == "already-completed",
            "late cancellation preserves natural failure");
        var interrupted = Job("interrupted"); journal.TryBegin(interrupted);
        journal.RequestCancellation(request with { JobId = interrupted.Id, RequestId = Guid.NewGuid().ToString() });
        var recovered = new JobJournal(directory);
        check(recovered.Snapshot().Single(x => x.Job.Id == interrupted.Id).Update is
            { Status: "pending", Output.CancelResult: { Confirmed: false, State: "unconfirmed" } },
            "restart preserves unconfirmed cancellation and blocks duplicate publication");
        reject(() => journal.RequestCancellation(request with { RequestId = "invalid" }), "invalid cancellation identity is rejected");
        var pendingId = Guid.NewGuid().ToString();
        journal.TryBegin(Job(pendingId));
        journal.RequestCancellation(request with { JobId = pendingId, RequestId = Guid.NewGuid().ToString() });
        journal.Complete(pendingId, "pending", "remote not confirmed", null);
        var release = new AgentJob(Guid.NewGuid().ToString(), "fixture", "release-pending", new string('a', 64),
            JsonSerializer.SerializeToElement(new { targetJobId = pendingId, reason = "verified manually" }), DateTimeOffset.UtcNow.AddHours(1));
        journal.TryBegin(release); journal.ReleasePendingPublish(release);
        var released = journal.Snapshot().Single(x => x.Job.Id == pendingId);
        check(released.Update.Status == "failed" && released.Update.Output?.CancelResult == null,
            "manual pending release removes incompatible unconfirmed cancellation from terminal update");
    }

    private static void ArchiveChecks(string root, Action<bool, string> check)
    {
        var state = Path.Combine(root, "background-archive");
        var source = GitSource.SourceDirectory(state, "completed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "input.txt"), "retained source");
        var package = Path.Combine(state, "independent.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("output.txt").Open())) writer.Write("artifact");
        BuildWorkspaceArchive.QueueCompletedBuild(state, "completed", new BuildResult { Success = true, PackagePath = package }, true);
        check(Directory.Exists(source), "queueing maintenance does not synchronously scan or move publication inputs");
        var worker = new BuildWorkspaceArchive.Maintenance(state, _ => false);
        worker.StartIdleWork(); Thread.Sleep(150); worker.StopAsync().GetAwaiter().GetResult();
        check(Directory.Exists(source), "pending publication blocks its background archive");
        worker = new BuildWorkspaceArchive.Maintenance(state, _ => true);
        worker.StartIdleWork();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Directory.Exists(source) && DateTime.UtcNow < deadline) Thread.Sleep(50);
        worker.StopAsync().GetAwaiter().GetResult();
        check(!Directory.Exists(source) && Directory.GetFiles(Path.Combine(state, "build-workspace-archive", "sources"), "input.txt", SearchOption.AllDirectories).Length == 1,
            "idle maintenance archives completed publication inputs recoverably");
        var batchState = new BackendReleaseState { Result = new() { DatabaseState = "succeeded", Services = [new() { ServiceId = "api" }] } };
        var operations = new BackendReleaseOperations(_ => { }, _ => new(package, "", ""), _ => { },
            () => throw new InvalidOperationException("must not execute SQL"),
            (_, _) => new RemotePublishResult { Success = true }, _ => throw new IOException("fixture lease cleanup failed"));
        var result = BackendReleaseRunner.RunStages(new BackendReleasePlan(), batchState, "", () => { }, operations, value => value);
        check(result.Status == "succeeded" && batchState.Result.Services[0].State == "succeeded" &&
            batchState.Result.Services[0].Message.Contains("清理未完成"), "post-publish cleanup failure preserves success and records warning");
    }
}
