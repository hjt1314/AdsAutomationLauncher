using System.Text;
using System.Text.Json;

namespace AdsLauncher.LocalAgent;

internal static class SelfTest
{
    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "AdsLauncherAgent-SelfTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Self-test failed: " + name);
            checks++;
        }
        void Reject(Action action, string name)
        {
            try { action(); }
            catch { checks++; return; }
            throw new InvalidOperationException("Self-test did not reject: " + name);
        }
        var services = """
            [{"Id":"fixture-service","Name":"Fixture","Command":"do-not-export-this-command",
              "LocalSourceDir":"C:\\fixture\\source","Publish":{"Kind":0,"Host":"fixture.invalid",
              "PrivateKeyPath":"C:\\fixture\\private-key","Arguments":"--token=fixture-sensitive-token",
              "HostKeyFingerprint":"SHA256:fixture","ProtectedSecret":"","FrontendBuildCommand":"npm run build --token=fixture-sensitive-token","HealthCheckUrl":"https://fixture.invalid/health?token=not-known-to-redactor"}}]
            """;
        var profiles = """
            [{"Id":"fixture-profile","Name":"Fixture profile","Host":"fixture.invalid","ProtectedSecret":"",
              "PrivateKeyPath":"C:\\fixture\\private-key"}]
            """;
        var snapshot = ConfigurationSnapshot.Parse(services, profiles, new[] { "fixture-sensitive-token" });
        var inventory = snapshot.Inventory();
        var serialized = inventory.GetRawText();
        Check(inventory.GetProperty("services")[0].GetProperty("Id").GetString() == "fixture-service", "case-sensitive legacy Id");
        Check(inventory.GetProperty("profiles")[0].GetProperty("Id").GetString() == "fixture-profile", "profiles mapped");
        Check(!serialized.Contains("ProtectedSecret") && !serialized.Contains("PrivateKeyPath"), "secret fields absent");
        Check(!serialized.Contains("do-not-export-this-command") && !inventory.GetProperty("services")[0].TryGetProperty("Command", out _), "local command absent");
        Check(!serialized.Contains("private-key") && !serialized.Contains("fixture-sensitive-token"), "secrets sanitized");
        Check(inventory.GetProperty("services")[0].GetProperty("Publish").GetProperty("Arguments").GetString() == "已配置，保留在当前电脑", "arguments retained locally");
        Check(inventory.GetProperty("services")[0].GetProperty("Publish").GetProperty("FrontendBuildCommand").GetString() == "已配置，保留在当前电脑", "build command retained locally");
        Check(!serialized.Contains("not-known-to-redactor") && inventory.GetProperty("services")[0].GetProperty("Publish").GetProperty("HealthCheckUrl").GetString() == "已配置，保留在当前电脑", "health URL retained locally");
        Check(serialized.Contains("C:\\\\fixture\\\\source"), "source path preserved");
        Check(snapshot.Revision.Length == 64 && snapshot.Revision == ConfigurationSnapshot.Parse(services, profiles, Array.Empty<string>()).Revision, "stable revision");
        Check(snapshot.Revision != ConfigurationSnapshot.Parse(services + " ", profiles, Array.Empty<string>()).Revision, "revision follows file content");
        Reject(() => ConfigurationSnapshot.Parse("[{\"Id\":\"same\"},{\"Id\":\"same\"}]", "[]", Array.Empty<string>()), "duplicate service IDs");
        var redactor = new Redactor(new[] { "fixture-secret" });
        var clean = redactor.Clean("password=abc token=xyz Bearer abc.def https://a:b@fixture.invalid fixture-secret", 1000);
        Check(!clean.Contains("=abc") && !clean.Contains("=xyz") && !clean.Contains("abc.def") && !clean.Contains("a:b@") && !clean.Contains("fixture-secret"), "structured secrets removed");
        var tail = Redactor.TailUtf8(new string('中', 40000) + "😀", 65536);
        Check(Encoding.UTF8.GetByteCount(tail) <= 65536 && !tail.Contains('\ufffd') && tail.EndsWith("😀"), "UTF-8 bound");
        var job = new AgentJob("fixture-job", "fixture-service", "publish", snapshot.Revision,
            JsonSerializer.SerializeToElement(new { }), DateTimeOffset.UtcNow.AddMinutes(2));
        AgentRunner.ValidateEnvelope(job);
        checks++;
        Reject(() => AgentRunner.ValidateEnvelope(job with { Arguments = JsonSerializer.SerializeToElement(new { command = "not-allowed" }) }), "command injection");
        Reject(() => AgentRunner.ValidateEnvelope(job with { Id = "../escape" }), "receipt path traversal");
        Reject(() => AgentRunner.ValidateEnvelope(job with { Action = "cleanup" }), "unapproved action");
        var journal = new JobJournal(Path.Combine(root, "journal"));
        Check(journal.TryBegin(job), "first acceptance");
        Check(!journal.TryBegin(job), "duplicate acceptance suppressed");
        var initial = journal.Snapshot();
        journal.Log(job.Id, new string('a', 40000));
        Check(Encoding.UTF8.GetByteCount(journal.Snapshot()[0].Update.Logs!) == 32768, "callback log bound");
        journal.Complete(job.Id, "succeeded", "Fixture only", null);
        journal.Acknowledge(new[] { job.Id }, initial);
        Check(journal.Snapshot().Length == 1 && journal.Snapshot()[0].Update.Status == "succeeded", "stale acknowledgement does not lose completion");
        journal.Acknowledge(new[] { job.Id }, journal.Snapshot());
        Check(journal.Snapshot().Length == 0, "completion acknowledged");
        Check(!journal.TryBegin(job) && journal.Snapshot().Length == 1, "repeated job reports durable receipt");
        var interrupted = job with { Id = "interrupted" };
        Check(journal.TryBegin(interrupted), "second receipt");
        var reopened = new JobJournal(Path.Combine(root, "journal"));
        Check(reopened.HasPending && reopened.Snapshot().Single(r => r.Job.Id == "interrupted").Update.Status == "pending", "restart marks uncertain operation pending");
        Check(!reopened.TryBegin(interrupted), "interrupted operation is never retried");
        Check(reopened.Snapshot().Single(r => r.Job.Id == job.Id).Update.Status == "succeeded", "restart preserves successful operation");
        var corruptDirectory = Path.Combine(root, "corrupt");
        Directory.CreateDirectory(corruptDirectory);
        File.WriteAllText(Path.Combine(corruptDirectory, "job-corrupt.json"), "{partial", Encoding.UTF8);
        Reject(() => new JobJournal(corruptDirectory), "partial receipt fails closed");
        var connection = new ConnectionSettings(Program.SiteOrigin, "fixture-site-token", Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), "fixture-agent", @"C:\fixture\services.json", @"C:\fixture\profiles.json");
        connection.Validate();
        checks++;
        Reject(() => (connection with { SiteUrl = "http://ads-launcher-edy.teranpu.chatgpt.site" }).Validate(), "HTTPS required");
        Reject(() => (connection with { SiteUrl = "https://user:password@fixture.invalid" }).Validate(), "URL credentials rejected");
        Reject(() => (connection with { AgentToken = "x\r\ny" }).Validate(), "header injection");
        var readJob = job with { Action = "read-logs", Arguments = JsonSerializer.SerializeToElement(new { channel = "stderr", query = "fixture" }) };
        AgentRunner.ValidateEnvelope(readJob);
        checks++;
        var replayDirectory = Path.Combine(root, "bounded-replay");
        var replayJournal = new JobJournal(replayDirectory);
        var escapedOutput = new string('\u0001', 64 * 1024);
        var escapedLogs = new string('\u0002', 32 * 1024);
        for (var index = 0; index < 25; index++)
        {
            var historical = readJob with { Id = "large-history-" + index.ToString("D2") };
            replayJournal.TryBegin(historical);
            replayJournal.Log(historical.Id, escapedLogs);
            replayJournal.Complete(historical.Id, "succeeded", "Fixture only", new(escapedOutput, DateTimeOffset.UtcNow));
        }
        replayJournal = new JobJournal(replayDirectory);
        var syncPayload = new AgentRunner.SyncPayload(1, "fixture-agent", "fixture-computer", snapshot.Revision,
            JsonSerializer.SerializeToElement(new { services = Array.Empty<object>(), padding = new string('x', 650000) }),
            new[] { new AgentRunner.RuntimeReport("fixture-service", "unknown", "尚未查询", null) },
            Array.Empty<JobUpdate>(), true, "");
        var originalOversized = JsonSerializer.SerializeToUtf8Bytes(syncPayload with
        {
            Updates = replayJournal.Snapshot().Select(r => r.Update).ToArray()
        }, Program.Json);
        Check(originalOversized.Length > 800000, "reproduces restarted history exceeding server limit");
        var inventoryBatch = AgentRunner.BuildSyncBatch(syncPayload, replayJournal.Snapshot());
        Check(inventoryBatch.Bytes.Length <= AgentRunner.SyncRequestBudgetBytes && inventoryBatch.IncludesInventory && inventoryBatch.Receipts.Length == 0,
            "large inventory is sent separately before history");
        replayJournal.Acknowledge(replayJournal.Snapshot().Select(r => r.Job.Id), inventoryBatch.Receipts);
        Check(replayJournal.Snapshot().Length == 20, "inventory-only ack cannot discard unsent receipts");
        var withoutInventory = syncPayload with { Inventory = null };
        var firstReplay = AgentRunner.BuildSyncBatch(withoutInventory, replayJournal.Snapshot());
        Check(firstReplay.Bytes.Length <= AgentRunner.SyncRequestBudgetBytes && firstReplay.Receipts.Length == 1,
            "actual escaped UTF-8 bytes limit each batch");
        Check(AgentRunner.BuildSyncBatch(withoutInventory, firstReplay.Receipts, firstReplay.Bytes.Length).Bytes.Length == firstReplay.Bytes.Length,
            "exact encoded-byte boundary accepted");
        Reject(() => AgentRunner.BuildSyncBatch(withoutInventory, firstReplay.Receipts, firstReplay.Bytes.Length - 1),
            "one-byte oversize receipt is retained without transmission");
        var acceptedIds = new HashSet<string>(StringComparer.Ordinal);
        var replayBatches = 0;
        while (replayJournal.Snapshot().Length > 0 && replayBatches < 30)
        {
            var batch = AgentRunner.BuildSyncBatch(withoutInventory, replayJournal.Snapshot());
            using var request = JsonDocument.Parse(batch.Bytes);
            Check(batch.Bytes.Length <= AgentRunner.SyncRequestBudgetBytes && !batch.IncludesInventory &&
                request.RootElement.GetProperty("inventory").ValueKind == JsonValueKind.Null,
                "history body stays bounded without repeating inventory");
            Check(request.RootElement.GetProperty("updates")[0].GetProperty("output").GetProperty("text").GetString() == escapedOutput,
                "batching preserves complete receipt output and escaping");
            foreach (var receipt in batch.Receipts) Check(acceptedIds.Add(receipt.Job.Id), "receipt transmitted once after acknowledged");
            replayJournal.Acknowledge(batch.Receipts.Select(r => r.Job.Id), batch.Receipts);
            replayBatches++;
        }
        Check(acceptedIds.Count == 25 && replayJournal.Snapshot().Length == 0 && replayBatches == 25,
            "all restarted historical receipts drain across bounded requests");
        var oversizedMetadata = syncPayload with { Inventory = JsonSerializer.SerializeToElement(new { padding = new string('x', 700000) }) };
        Reject(() => AgentRunner.BuildSyncBatch(oversizedMetadata, firstReplay.Receipts), "oversized metadata never sends a failing request");
        replayJournal = new JobJournal(replayDirectory);
        var priorityJob = readJob with { Id = "active-after-history" };
        replayJournal.TryBegin(priorityJob);
        Check(replayJournal.Snapshot()[0].Job.Id == priorityJob.Id, "active job heartbeat precedes historical replay");
        var selfHosted = (connection with { SiteUrl = "https://launcher.fixture.invalid:8443/", SiteAccessToken = "" }).Normalize();
        Check(selfHosted.Origin == "https://launcher.fixture.invalid:8443" && selfHosted.BaseUrl == selfHosted.Origin &&
            selfHosted.SiteUrl == selfHosted.Origin && !selfHosted.UsesSitesAuthorization, "root HTTPS origin remains compatible");
        var subpath = (selfHosted with { SiteUrl = "https://launcher.fixture.invalid:8443/launcher/", SiteAccessToken = "unused-sites-token" }).Normalize();
        Check(subpath.Origin == selfHosted.Origin && subpath.BaseUrl == selfHosted.Origin + "/launcher" &&
            subpath.SiteUrl == subpath.BaseUrl && subpath.SiteAccessToken == "", "HTTPS subpath survives normalization without Sites credentials");
        var nestedSubpath = (selfHosted with { SiteUrl = "https://launcher.fixture.invalid:8443/Tools/launcher_1-x/" }).Normalize();
        Check(nestedSubpath.BaseUrl == selfHosted.Origin + "/Tools/launcher_1-x", "nested deployment path and case preserved");
        Check(subpath.Normalize() == subpath && new Uri(subpath.BaseUrl + "/api/agent/sync").AbsolutePath == "/launcher/api/agent/sync",
            "normalized subpath is stable and sync endpoint retains prefix");
        foreach (var invalidPath in new[] { "//launcher", "/launcher//nested", "/launcher//", "/launcher/.", "/launcher/..", "/launcher/../other",
            "/launcher/./other", "/%2e%2e/launcher", "/launcher%2fother", "/launcher%2Fother", "/launcher%5Cother", "/launcher%252Fother",
            "/launcher\\other", "\\launcher", "/launcher space", "/launcher%20space", "/launcher?x=1", "/launcher#setup=fixture", "/launcher?", "/launcher#",
            "/launcher;other", "/启动器", "/launcher\r\n", "/launcher\t" })
            Reject(() => (selfHosted with { SiteUrl = selfHosted.Origin + invalidPath }).Validate(), "unsafe deployment path rejected: " + invalidPath.Replace('\r', '_').Replace('\n', '_').Replace('\t', '_'));
        Reject(() => (subpath with { SiteUrl = "http://launcher.fixture.invalid/launcher" }).Validate(), "subpath cannot weaken HTTPS requirement");
        Reject(() => (subpath with { SiteUrl = "https://user:password@launcher.fixture.invalid/launcher" }).Validate(), "subpath rejects embedded credentials");
        Reject(() => (subpath with { SiteUrl = "https://launcher.fixture.invalid\n/launcher" }).Validate(), "authority control characters rejected");
        Reject(() => (selfHosted with { SiteUrl = "https://launcher.fixture.invalid/?token=x" }).Validate(), "URL query rejected");
        Reject(() => (selfHosted with { SiteUrl = "https://launcher.fixture.invalid/#fragment" }).Validate(), "URL fragment rejected");
        Reject(() => (selfHosted with { AgentToken = new string('a', 64) }).Validate(), "trivially weak agent token rejected");
        using (var selfHostedClient = new HttpClient())
        {
            AgentRunner.ConfigureClientHeaders(selfHostedClient, selfHosted);
            Check(!selfHostedClient.DefaultRequestHeaders.Contains("OAI-Sites-Authorization") &&
                selfHostedClient.DefaultRequestHeaders.GetValues("X-Launcher-Agent-Token").Single() == selfHosted.AgentToken,
                "self-hosted authentication never sends Sites credentials");
        }
        using (var sitesClient = new HttpClient())
        {
            AgentRunner.ConfigureClientHeaders(sitesClient, connection);
            Check(sitesClient.DefaultRequestHeaders.Contains("OAI-Sites-Authorization"), "legacy Sites authentication preserved");
        }
        var migrationRoot = Path.Combine(root, "migration");
        Directory.CreateDirectory(migrationRoot);
        var migrationServices = Path.Combine(migrationRoot, "services.json");
        var migrationProfiles = Path.Combine(migrationRoot, "profiles.json");
        File.WriteAllText(migrationServices, """
            [{"Id":"m-service","Name":"Migration fixture","Extension":{"preserve":7},"Publish":{"Host":"fixture.invalid","Username":"fixture","HostKeyFingerprint":"SHA256:fixture","ProtectedSecret":"foreign-dpapi-fixture","FutureField":true}},
            {"Id":"untouched","Name":"Untouched fixture","Publish":{"Host":"other.invalid","ProtectedSecret":""}}]
            """, Encoding.UTF8);
        File.WriteAllText(migrationProfiles, """
            [{"Id":"m-profile","Name":"Migration profile","Host":"fixture.invalid","Username":"fixture","HostKeyFingerprint":"SHA256:fixture","ProtectedSecret":"foreign-dpapi-fixture","Extension":"keep"}]
            """, Encoding.UTF8);
        var originalServices = File.ReadAllBytes(migrationServices);
        var originalProfiles = File.ReadAllBytes(migrationProfiles);
        var migrated = selfHosted with { ServicesPath = migrationServices, ProfilesPath = migrationProfiles };
        var migratedState = Path.Combine(migrationRoot, "state");
        Reject(() => ConfigurationMaintenance.Configure(migratedState, migrated), "foreign credential ciphertext cannot silently configure");
        var credentialRequest = new CredentialUpdate(migrationServices, migrationProfiles, "m-profile", new[] { "m-service" }, "synthetic credential for fixture", null);
        Reject(() => ConfigurationMaintenance.UpdateCredentials(credentialRequest with { ServiceIds = new[] { "m-service", "untouched" } }),
            "unrelated service identities cannot share accidental credential change");
        Check(File.ReadAllBytes(migrationServices).SequenceEqual(originalServices), "rejected selection preserves original bytes");
        var credentialResult = ConfigurationMaintenance.UpdateCredentials(credentialRequest);
        Check(credentialResult.Services == 1 && credentialResult.Profiles == 1, "explicit credential selections updated");
        using (var migratedServiceJson = JsonDocument.Parse(File.ReadAllBytes(migrationServices)))
        {
            var selectedService = migratedServiceJson.RootElement[0];
            Check(selectedService.GetProperty("Extension").GetProperty("preserve").GetInt32() == 7 &&
                selectedService.GetProperty("Publish").GetProperty("FutureField").GetBoolean(), "unknown configuration fields preserved");
            var encryptedSecret = selectedService.GetProperty("Publish").GetProperty("ProtectedSecret").GetString()!;
            Check(AdsAutomationLauncher.Services.RemotePublishManager.UnprotectSecret(encryptedSecret) == credentialRequest.Secret &&
                !File.ReadAllText(migrationServices).Contains(credentialRequest.Secret), "credential is current-user DPAPI ciphertext");
            Check(migratedServiceJson.RootElement[1].GetProperty("Publish").GetProperty("ProtectedSecret").GetString() == "", "unselected service preserved");
        }
        Check(Directory.GetFiles(migrationRoot, "services.json.backup-*").Any(path => File.ReadAllBytes(path).SequenceEqual(originalServices)) &&
            Directory.GetFiles(migrationRoot, "profiles.json.backup-*").Any(path => File.ReadAllBytes(path).SequenceEqual(originalProfiles)),
            "credential backups retain both original files byte-for-byte");
        ConfigurationMaintenance.Configure(migratedState, migrated);
        Check(ConfigurationMaintenance.LoadConnection(migratedState).Origin == migrated.Origin, "new Windows-user protected connection loads");
        Reject(() => ConfigurationMaintenance.Configure(migratedState, migrated), "configure does not overwrite existing connection");
        var pendingMigration = new JobJournal(migratedState);
        var pendingMigrationJob = job with { Id = "migration-pending" };
        pendingMigration.TryBegin(pendingMigrationJob);
        pendingMigration.Complete(pendingMigrationJob.Id, "pending", "Fixture pending", null);
        var receiptBytes = File.ReadAllBytes(Path.Combine(migratedState, "job-migration-pending.json"));
        var pendingConnectionBytes = File.ReadAllBytes(Path.Combine(migratedState, "connection.protected"));
        Reject(() => ConfigurationMaintenance.Reconfigure(migratedState, migrated with { SiteUrl = "https://other.fixture.invalid" }), "pending migration cannot change origin");
        Reject(() => ConfigurationMaintenance.Reconfigure(migratedState, migrated with { SiteUrl = migrated.Origin + "/launcher" }),
            "pending migration cannot change deployment path on the same origin");
        Check(File.ReadAllBytes(Path.Combine(migratedState, "connection.protected")).SequenceEqual(pendingConnectionBytes) &&
            File.ReadAllBytes(Path.Combine(migratedState, "job-migration-pending.json")).SequenceEqual(receiptBytes),
            "rejected same-origin path migration preserves connection and receipt bytes");
        Reject(() => ConfigurationMaintenance.Reconfigure(migratedState, migrated with { AgentId = "other-agent" }), "pending migration cannot change agent identity");
        ConfigurationMaintenance.Reconfigure(migratedState, migrated with { AgentToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) });
        Check(File.ReadAllBytes(Path.Combine(migratedState, "job-migration-pending.json")).SequenceEqual(receiptBytes) &&
            new JobJournal(migratedState).HasPending, "same-site credential rotation preserves pending receipt bytes");
        Check(Directory.GetFiles(migratedState, "connection.protected.backup-*").Length == 1, "reconfiguration preserves protected connection backup");
        var connectionFile = Path.Combine(migratedState, "connection.protected");
        File.Copy(connectionFile, connectionFile + ".fixture-before-foreign-user");
        File.WriteAllBytes(connectionFile, new byte[] { 1, 2, 3 });
        Reject(() => ConfigurationMaintenance.Reconfigure(migratedState, migrated), "unreadable old DPAPI plus pending fails closed");
        var clearState = Path.Combine(migrationRoot, "state-no-pending");
        Directory.CreateDirectory(clearState);
        File.WriteAllBytes(Path.Combine(clearState, "connection.protected"), new byte[] { 1, 2, 3 });
        ConfigurationMaintenance.Reconfigure(clearState, migrated);
        Check(ConfigurationMaintenance.LoadConnection(clearState).Origin == migrated.Origin &&
            Directory.GetFiles(clearState, "connection.protected.backup-*").Any(path => File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3 })),
            "explicit no-pending cross-user replacement preserves old unreadable DPAPI backup");
        var subpathState = Path.Combine(migrationRoot, "state-subpath");
        ConfigurationMaintenance.Configure(subpathState, migrated);
        var subpathJournal = new JobJournal(subpathState);
        var beforePathJob = job with { Id = "completed-before-subpath" };
        subpathJournal.TryBegin(beforePathJob);
        subpathJournal.Complete(beforePathJob.Id, "succeeded", "Fixture complete", null);
        var completedPathReceipt = File.ReadAllBytes(Path.Combine(subpathState, "job-completed-before-subpath.json"));
        var pathMigration = migrated with { SiteUrl = migrated.Origin + "/launcher/" };
        ConfigurationMaintenance.Reconfigure(subpathState, pathMigration);
        var restoredSubpath = ConfigurationMaintenance.LoadConnection(subpathState);
        Check(restoredSubpath.BaseUrl == migrated.Origin + "/launcher" && restoredSubpath.AgentId == migrated.AgentId &&
            restoredSubpath.AgentToken == migrated.AgentToken && File.ReadAllBytes(Path.Combine(subpathState, "job-completed-before-subpath.json")).SequenceEqual(completedPathReceipt),
            "no-pending path migration preserves identity, token and completed receipts");
        var pathPendingJob = job with { Id = "subpath-pending" };
        subpathJournal.TryBegin(pathPendingJob);
        subpathJournal.Complete(pathPendingJob.Id, "pending", "Fixture pending", null);
        Reject(() => ConfigurationMaintenance.Reconfigure(subpathState, pathMigration with { SiteUrl = migrated.Origin }), "pending subpath cannot migrate back to root");
        Reject(() => ConfigurationMaintenance.Reconfigure(subpathState, pathMigration with { SiteUrl = migrated.Origin + "/other" }), "pending subpath cannot migrate to sibling");
        Reject(() => ConfigurationMaintenance.Reconfigure(subpathState, pathMigration with { SiteUrl = migrated.Origin + "/Launcher" }), "path case changes are treated as migration");
        var pathPendingReceipt = File.ReadAllBytes(Path.Combine(subpathState, "job-subpath-pending.json"));
        ConfigurationMaintenance.Reconfigure(subpathState, pathMigration with { AgentToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) });
        Check(ConfigurationMaintenance.LoadConnection(subpathState).BaseUrl == restoredSubpath.BaseUrl &&
            File.ReadAllBytes(Path.Combine(subpathState, "job-subpath-pending.json")).SequenceEqual(pathPendingReceipt),
            "same-subpath trailing slash credential rotation preserves pending receipt");
        var serviceBytesBeforeProfileOnly = File.ReadAllBytes(migrationServices);
        var profileOnly = ConfigurationMaintenance.UpdateCredentials(credentialRequest with { ServiceIds = Array.Empty<string>(), Secret = "synthetic profile-only credential" });
        Check(profileOnly.Services == 0 && profileOnly.Profiles == 1 && File.ReadAllBytes(migrationServices).SequenceEqual(serviceBytesBeforeProfileOnly),
            "profile-only update does not rewrite services");
        var keyFixture = Path.Combine(migrationRoot, "fixture.key");
        File.WriteAllText(keyFixture, "Synthetic fixture only; not a usable key.", Encoding.UTF8);
        var keyServices = Path.Combine(migrationRoot, "key-services.json");
        var keyProfiles = Path.Combine(migrationRoot, "key-profiles.json");
        File.WriteAllText(keyServices, """
            [{"Id":"key-service","Publish":{"Host":"key.invalid","Username":"fixture","Authentication":1,"PrivateKeyPath":"missing-old-key","ProtectedSecret":"foreign-dpapi-fixture"}}]
            """, Encoding.UTF8);
        File.WriteAllText(keyProfiles, "[]", Encoding.UTF8);
        var keyUpdate = new CredentialUpdate(keyServices, keyProfiles, null, new[] { "key-service" }, "", keyFixture);
        Reject(() => ConfigurationMaintenance.UpdateCredentials(keyUpdate with { PrivateKeyPath = null }), "missing migrated private key fails closed");
        ConfigurationMaintenance.UpdateCredentials(keyUpdate);
        using (var keyJson = JsonDocument.Parse(File.ReadAllBytes(keyServices)))
        {
            var keySettings = keyJson.RootElement[0].GetProperty("Publish");
            Check(keySettings.GetProperty("PrivateKeyPath").GetString() == keyFixture &&
                keySettings.GetProperty("ProtectedSecret").GetString() == "", "explicit private key relocation supports empty passphrase");
        }
        Reject(() => ConfigurationMaintenance.UpdateCredentials(credentialRequest with { PrivateKeyPath = keyFixture }),
            "password authentication cannot silently switch to private key");
        var pendingWithoutConnection = Path.Combine(migrationRoot, "pending-without-connection");
        var pendingWithoutConnectionJournal = new JobJournal(pendingWithoutConnection);
        pendingWithoutConnectionJournal.TryBegin(job with { Id = "imported-unfinished" });
        Reject(() => ConfigurationMaintenance.Configure(pendingWithoutConnection, migrated), "fresh protected connection cannot bypass imported unfinished receipts");
        GitSourceSelfTest.Run(root, Check, Reject);
        FrontendGitBuildSelfTest.Run(root, Check, Reject);
        PublishProgressSelfTest.Run(root, Check, Reject);
        PublishRecoverySelfTest.Run(root, Check, Reject);
        JournalMemorySelfTest.Run(root, Check, Reject);
        BuildWorkspaceArchiveSelfTest.Run(root, Check, Reject);
        SshStartupRetrySelfTest.Run(Check);
        BackendReleaseSelfTest.Run(root, Check, Reject);
        ManualSqlSelfTest.Run(root, Check, Reject);
        SqlExecutionProcessSelfTest.Run(root, Check);
        AgentControlSelfTest.Run(root, Check, Reject);
        CredentialRevisionHistory.RunSelfTest(root, Check, Reject);
        Console.WriteLine($"SELF-TEST PASS: {checks} checks; no network or business commands executed.");
        Console.WriteLine("Recoverable fixture files retained at: " + root);
        return 0;
    }
}
