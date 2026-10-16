using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Services;

namespace AdsLauncher.LocalAgent;

internal static class SqlExecutionProcessSelfTest
{
    internal static void Run(string root, Action<bool, string> check)
    {
        var directory = Path.Combine(root, "sql-process");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manual.ps1"), RemoteSqlExecutionScript.Content, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(directory, "upgrade.ps1"), RemoteDatabaseUpgradeScript.Content, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(directory, "fake-sqlcmd.cs"), FakeSqlCmd, new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(directory, "verify.ps1"), VerificationScript, new UTF8Encoding(true));
        var expectedArguments = new[]
        {
            "-?", "-S", @"fixture\SQL", "-Q", "SELECT N'quoted value';", "-i",
            @"C:\folder with spaces\trail\", "", "literal\"quote", @"two\\slashes",
            @"C:\no spaces\end\\", "a\\\"b", "-b", "&& echo not-a-shell"
        };
        File.WriteAllBytes(Path.Combine(directory, "arguments.json"), JsonSerializer.SerializeToUtf8Bytes(expectedArguments));

        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = directory
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(directory, "verify.ps1") })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("SQL process self-test could not start Windows PowerShell.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(true);
            process.WaitForExit();
            throw new TimeoutException("SQL process self-test timed out; fixtures retained at " + directory);
        }
        Task.WaitAll(output, error);
        File.WriteAllText(Path.Combine(directory, "powershell.stdout.log"), output.Result, Encoding.UTF8);
        File.WriteAllText(Path.Combine(directory, "powershell.stderr.log"), error.Result, Encoding.UTF8);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("SQL process self-test failed: " + error.Result.Trim() + "; fixtures: " + directory);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "report.json"), Encoding.UTF8));
        foreach (var result in report.RootElement.GetProperty("checks").EnumerateArray())
            check(result.GetProperty("passed").GetBoolean(), result.GetProperty("name").GetString()!);
        Console.WriteLine("SQL process and persistent-status fixtures: " + directory);
    }

    private const string FakeSqlCmd = """
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
internal static class FixtureSqlCmd {
    public static int Main(string[] args) {
        if (args.Length == 4 && (args[0] == "--hold-read" || args[0] == "--hold-read-until")) {
            using (var stream = new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.Read)) {
                File.WriteAllText(args[2], "ready");
                if (args[0] == "--hold-read") System.Threading.Thread.Sleep(Int32.Parse(args[3]));
                else {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                    while (!File.Exists(args[3]) && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(10);
                }
            }
            return 0;
        }
        var lines = new List<string>();
        lines.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(Environment.CommandLine)));
        foreach (string argument in args) lines.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(argument)));
        File.WriteAllLines(Environment.GetEnvironmentVariable("ADS_SQL_FIXTURE_CAPTURE"), lines.ToArray());
        if (args.Length == 1 && args[0] == "-?") {
            byte[] bytes = Convert.FromBase64String(Environment.GetEnvironmentVariable("ADS_SQL_FIXTURE_HELP"));
            using (var stream = Console.OpenStandardOutput()) stream.Write(bytes, 0, bytes.Length);
        }
        return 0;
    }
}
""";

    private const string VerificationScript = """
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Set-StrictMode -Version 2
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$root=$PSScriptRoot
$checks=New-Object 'System.Collections.Generic.List[object]'
function Check([bool]$condition,[string]$name) {
    $checks.Add([pscustomobject]@{name=$name;passed=$condition})
    if(!$condition){throw $name}
}
function Function-Source([string]$path) {
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    if($errors.Count){throw ('Invalid fixture source: '+$errors[0].Message)}
    return (($ast.EndBlock.Statements|Where-Object {$_ -is [Management.Automation.Language.FunctionDefinitionAst]}|ForEach-Object {$_.Extent.Text}) -join "`n")
}
function Capture-Arguments {
    $lines=[IO.File]::ReadAllLines($env:ADS_SQL_FIXTURE_CAPTURE)
    $items=New-Object 'System.Collections.Generic.List[string]'
    for($i=1;$i -lt $lines.Length;$i++){$items.Add([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($lines[$i])))}
    return [pscustomobject]@{Raw=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($lines[0]));Arguments=$items.ToArray()}
}
function Help-Bytes([string]$text,[int]$codePage=65001) {
    $env:ADS_SQL_FIXTURE_HELP=[Convert]::ToBase64String([Text.Encoding]::GetEncoding($codePage).GetBytes($text))
}
function Start-ReadLock([string]$filename,[int]$milliseconds,[string]$releasePath='') {
    $ready=$filename+'.lock-ready-'+[Guid]::NewGuid().ToString('N')
    $info=[Diagnostics.ProcessStartInfo]::new()
    $info.FileName=$fake
    $info.Arguments=$(if($releasePath){'--hold-read-until "'+$filename+'" "'+$ready+'" "'+$releasePath+'"'}else{'--hold-read "'+$filename+'" "'+$ready+'" '+$milliseconds})
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $process=[Diagnostics.Process]::Start($info)
    $deadline=[DateTime]::UtcNow.AddSeconds(10)
    while(![IO.File]::Exists($ready)) {
        if($process.HasExited -or [DateTime]::UtcNow -gt $deadline){throw 'Fixture read lock did not become ready'}
        Start-Sleep -Milliseconds 10
    }
    return $process
}
try {
    $fakeDirectory=Join-Path $root 'fake sqlcmd with spaces'
    [IO.Directory]::CreateDirectory($fakeDirectory)|Out-Null
    $fake=Join-Path $fakeDirectory 'sqlcmd.exe'
    Add-Type -TypeDefinition ([IO.File]::ReadAllText((Join-Path $root 'fake-sqlcmd.cs'))) -OutputAssembly $fake -OutputType ConsoleApplication
    $env:ADS_SQL_FIXTURE_CAPTURE=Join-Path $root 'captured-arguments.txt'
    Help-Bytes ''
    . ([scriptblock]::Create((Function-Source (Join-Path $root 'manual.ps1'))))
    Initialize-ProcessRunner
    $arguments=[string[]]([IO.File]::ReadAllText((Join-Path $root 'arguments.json'))|ConvertFrom-Json)
    $result=[AdsLauncherSql.SafeProcess]::Run($fake,$arguments,$null,$root,10,$true,$null)
    $capture=Capture-Arguments
    Check ($result.ExitCode -eq 0 -and !$result.TimedOut) 'Real PowerShell starts the child executable through SafeProcess'
    Check ($capture.Arguments.Count -eq $arguments.Count) 'Child argument count preserves empty arguments'
    for($i=0;$i -lt $arguments.Count;$i++) { Check ($capture.Arguments[$i] -ceq $arguments[$i]) ('Child argv boundary '+$i) }
    Check (!$capture.Raw.Contains('"-?"') -and !$capture.Raw.Contains('"-S"') -and !$capture.Raw.Contains('"-b"')) 'Simple sqlcmd switches are not quoted in the native command line'

    $context=[pscustomobject]@{SqlCmd=$fake;Connection=[System.Data.SqlClient.SqlConnectionStringBuilder]::new('Server=fixture.invalid;Database=fixture;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5');Arguments=@()}
    $modern="Microsoft (R) SQL Server Command Line Tool`r`nVersion 17.0.1000.7 NT`r`n-N[s|m|o] encryption`r`n"
    $chinese="Microsoft (R) SQL Server 命令行工具`r`n版本 17.0.1000.7 NT`r`n-N[s|m|o] 加密连接`r`n"
    foreach($case in @(
        [pscustomobject]@{Name='English';Help=$modern;CodePage=65001;Encrypt=$true;Flag='-Nm'},
        [pscustomobject]@{Name='Chinese';Help=$chinese;CodePage=65001;Encrypt=$false;Flag='-No'},
        [pscustomobject]@{Name='GBK';Help=$chinese;CodePage=936;Encrypt=$true;Flag='-Nm'}
    )) {
        Help-Bytes $case.Help $case.CodePage
        $context.Connection.Encrypt=$case.Encrypt
        Test-SqlEnvironment $context
        $capture=Capture-Arguments
        Check ($capture.Arguments -contains '-Q' -and $capture.Arguments -contains 'SET NOCOUNT ON; SELECT 1;') ($case.Name+' help permits only the expected connection probe')
        Check ($capture.Arguments -contains $case.Flag -and $capture.Arguments -contains '-C') ($case.Name+' help preserves configured encryption and certificate arguments')
        Check (!$capture.Raw.Contains('"-Q"') -and !$capture.Raw.Contains('"-C"')) ($case.Name+' probe switches remain unquoted')
    }
    Help-Bytes "Microsoft (R) SQL Server Command Line Tool`r`nVersion 15.0.2000 NT`r`n-N encryption`r`n"
    $context.Connection.Encrypt=$true
    Test-SqlEnvironment $context
    $capture=Capture-Arguments
    Check ($capture.Arguments -contains '-N' -and $capture.Arguments -notcontains '-Nm') 'Legacy ODBC help retains its supported encryption flag'
    $context.Connection.Encrypt=$false
    $code=''
    try{Test-SqlEnvironment $context}catch{$code=$_.Exception.Message}
    Check ($code -eq 'EncryptionUnsupported') 'Legacy ODBC cannot silently downgrade an unexpressible encryption setting'

    foreach($case in @(
        [pscustomobject]@{Name='Old ODBC';Help="Microsoft (R) SQL Server Command Line Tool`r`nVersion 14.0.1000 NT`r`n-N[s|m|o]"},
        [pscustomobject]@{Name='Go sqlcmd';Help="sqlcmd: Go SQL client`r`nVersion: v1.9.0`r`n-N[s|m|o]"},
        [pscustomobject]@{Name='Unrelated version';Help="Microsoft (R) SQL Server Command Line Tool`r`nLicense information`r`nVersion 17.0.1000.7 NT`r`n-N[s|m|o]"}
    )) {
        Help-Bytes $case.Help
        $context.Connection.Encrypt=$true
        $code=''
        try{Test-SqlEnvironment $context}catch{$code=$_.Exception.Message}
        Check ($code -eq 'SqlCmdUnsupported') ($case.Name+' help is rejected before a connection probe')
        $capture=Capture-Arguments
        Check ($capture.Arguments.Count -eq 1 -and $capture.Arguments[0] -ceq '-?') ($case.Name+' rejection never starts a query')
    }

    foreach($scriptName in @('manual','upgrade')) {
        . ([scriptblock]::Create((Function-Source (Join-Path $root ($scriptName+'.ps1')))))
        foreach($state in @('Ready','Running','Succeeded','Failed','Pending','Acknowledged')) {
            foreach($shape in @('ordered','missing-fields')) {
                $caseDirectory=Join-Path $root ('status-'+$scriptName+'-'+$state+'-'+$shape)
                [IO.Directory]::CreateDirectory($caseDirectory)|Out-Null
                $script:request=[pscustomobject]@{ExecutionDirectory=$caseDirectory}
                if($shape -eq 'ordered'){$script:record=[ordered]@{State=$state;Success=$true;Pending=$true;UpdatedUtc='stale'}}
                else{$script:record=[pscustomobject]@{State=$state;UpdatedUtc='stale'}}
                Save-Record
                $saved=[IO.File]::ReadAllText((Join-Path $caseDirectory 'status.json'))|ConvertFrom-Json
                $expectedSuccess=$state -in @('Ready','Succeeded')
                $expectedPending=$state -in @('Running','Pending')
                Check ($saved.State -ceq $state -and $saved.Success -eq $expectedSuccess -and $saved.Pending -eq $expectedPending -and $saved.UpdatedUtc -ne 'stale') ($scriptName+' '+$state+' '+$shape+' flags are correct in the actual status.json')
            }
        }

        $shortDirectory=Join-Path $root ('short-lock-'+$scriptName)
        [IO.Directory]::CreateDirectory($shortDirectory)|Out-Null
        $shortStatus=Join-Path $shortDirectory 'status.json'
        [IO.File]::WriteAllText($shortStatus,'{"State":"Running","Success":false,"Pending":true,"marker":"original"}')
        $script:request=[pscustomobject]@{ExecutionDirectory=$shortDirectory}
        $script:record=[ordered]@{State='Succeeded';Success=$false;Pending=$true;UpdatedUtc='stale';marker='replacement'}
        $locker=Start-ReadLock $shortStatus 600
        try {
            Save-Record
            Check ($locker.WaitForExit(2000)) ($scriptName+' short read-lock child exits')
            $saved=[IO.File]::ReadAllText($shortStatus)|ConvertFrom-Json
            Check ($saved.State -ceq 'Succeeded' -and $saved.Success -and !$saved.Pending -and $saved.marker -ceq 'replacement') ($scriptName+' same status write succeeds after temporary shared-read lock')
            $backups=@(Get-ChildItem -LiteralPath $shortDirectory -Filter 'status.json.backup-*')
            Check ($backups.Count -eq 1 -and ([IO.File]::ReadAllText($backups[0].FullName)|ConvertFrom-Json).marker -ceq 'original') ($scriptName+' temporary lock preserves exactly one original status backup')
            Check (@(Get-ChildItem -LiteralPath $shortDirectory -Filter 'status.json.pending-*').Count -eq 0) ($scriptName+' retries consume the same pending file without generating duplicate writes')
        } finally { if(!$locker.HasExited){[void]$locker.WaitForExit(7000)};$locker.Dispose() }

        $longDirectory=Join-Path $root ('long-lock-'+$scriptName)
        [IO.Directory]::CreateDirectory($longDirectory)|Out-Null
        $longStatus=Join-Path $longDirectory 'status.json'
        $original='{"State":"Running","Success":false,"Pending":true,"marker":"original-long"}'
        [IO.File]::WriteAllText($longStatus,$original)
        $script:request=[pscustomobject]@{ExecutionDirectory=$longDirectory}
        $script:record=[ordered]@{State='Pending';Success=$true;Pending=$false;UpdatedUtc='stale';marker='pending-long'}
        $locker=Start-ReadLock $longStatus 5000
        try {
            $clock=[Diagnostics.Stopwatch]::StartNew();$code=''
            try{Save-Record}catch{$code=$_.Exception.Message}
            $clock.Stop()
            Check ($code -ceq 'StateUnavailable' -and $clock.ElapsedMilliseconds -lt 4000) ($scriptName+' persistent shared-read lock fails within the bounded write budget')
            Check ([IO.File]::ReadAllText($longStatus) -ceq $original) ($scriptName+' persistent lock preserves the original status bytes')
            $pending=@(Get-ChildItem -LiteralPath $longDirectory -Filter 'status.json.pending-*')
            Check ($pending.Count -eq 1) ($scriptName+' failed retries retain one recoverable pending status')
            $pendingValue=[IO.File]::ReadAllText($pending[0].FullName)|ConvertFrom-Json
            Check ($pendingValue.State -ceq 'Pending' -and !$pendingValue.Success -and $pendingValue.Pending) ($scriptName+' retained pending status keeps normalized outcome flags')
        } finally { if(!$locker.HasExited){[void]$locker.WaitForExit(7000)};$locker.Dispose() }

        $blockedDirectory=Join-Path $root ('non-sharing-'+$scriptName)
        [IO.Directory]::CreateDirectory($blockedDirectory)|Out-Null
        $blockedStatus=Join-Path $blockedDirectory 'status.json'
        [IO.File]::WriteAllText($blockedStatus,'{"State":"Running","marker":"read-only-original"}')
        [IO.File]::SetAttributes($blockedStatus,[IO.FileAttributes]::ReadOnly)
        $script:request=[pscustomobject]@{ExecutionDirectory=$blockedDirectory}
        $script:record=[ordered]@{State='Succeeded';Success=$false;Pending=$true;UpdatedUtc='stale'}
        $capturedBefore=[IO.File]::ReadAllText($env:ADS_SQL_FIXTURE_CAPTURE)
        $clock=[Diagnostics.Stopwatch]::StartNew();$code=''
        try{Save-Record}catch{$code=$_.Exception.Message}finally{[IO.File]::SetAttributes($blockedStatus,[IO.FileAttributes]::Normal)}
        $clock.Stop()
        Check ($code -ceq 'StateUnavailable' -and $clock.ElapsedMilliseconds -lt 500) ($scriptName+' non-sharing filesystem failure is not retried')
        Check (([IO.File]::ReadAllText($blockedStatus)|ConvertFrom-Json).marker -ceq 'read-only-original' -and @(Get-ChildItem -LiteralPath $blockedDirectory -Filter 'status.json.pending-*').Count -eq 1) ($scriptName+' non-sharing failure preserves existing data and its pending write')
        Check ([IO.File]::ReadAllText($env:ADS_SQL_FIXTURE_CAPTURE) -ceq $capturedBefore) ($scriptName+' status persistence never invokes or repeats the SQL child process')
    }

    $upgradePath=Join-Path $root 'upgrade.ps1'
    $tokens=$null;$errors=$null
    $upgradeAst=[Management.Automation.Language.Parser]::ParseFile($upgradePath,[ref]$tokens,[ref]$errors)
    $outer=@($upgradeAst.EndBlock.Statements|Where-Object {$_ -is [Management.Automation.Language.TryStatementAst]})[-1]
    $upgradeText=[IO.File]::ReadAllText($upgradePath)
    $errorHandling=$upgradeText.Substring($outer.Body.Extent.EndOffset,$outer.Extent.EndOffset-$outer.Body.Extent.EndOffset)
    $flowDirectory=Join-Path $root 'upgrade-post-commit-save-failure'
    [IO.Directory]::CreateDirectory($flowDirectory)|Out-Null
    $flowStatus=Join-Path $flowDirectory 'status.json'
    [IO.File]::WriteAllText($flowStatus,'{"State":"Running","Success":false,"Pending":true}')
    $script:request=[pscustomobject]@{ExecutionDirectory=$flowDirectory;RequestId='fixture-committed'}
    $script:record=[ordered]@{State='Running';Success=$false;Pending=$true;UpdatedUtc='stale';marker='committed-once'}
    $script:db=$null;$gate=$null;$transaction=$null;$commitUncertain=$false;$claimed=$true;$Mode='Execute'
    $script:businessActions=0;$script:saveCalls=0
    $script:releaseLockPath=Join-Path $flowDirectory 'release-reader'
    $script:flowLocker=Start-ReadLock $flowStatus 0 $script:releaseLockPath
    $script:productionSaveRecord=(Get-Item Function:\Save-Record).ScriptBlock
    function Save-Record {
        $script:saveCalls++
        if($script:saveCalls -eq 2){
            [IO.File]::WriteAllText($script:releaseLockPath,'release')
            if(!$script:flowLocker.WaitForExit(3000)){throw 'Fixture reader failed to release'}
        }
        & $script:productionSaveRecord
    }
    try {
        Invoke-Expression ('try {$script:businessActions++;$script:record.State="Succeeded";Save-Record}'+$errorHandling)
        $saved=[IO.File]::ReadAllText($flowStatus)|ConvertFrom-Json
        Check ($saved.State -ceq 'Pending' -and !$saved.Success -and $saved.Pending) 'Actual ADO outer catch preserves Pending after a post-commit status write sharing failure'
        Check ($script:businessActions -eq 1 -and $script:saveCalls -eq 2) 'ADO outer catch retries outcome persistence without replaying the committed action'
        $pending=@(Get-ChildItem -LiteralPath $flowDirectory -Filter 'status.json.pending-*')
        Check ($pending.Count -eq 1 -and ([IO.File]::ReadAllText($pending[0].FullName)|ConvertFrom-Json).State -ceq 'Succeeded') 'Post-commit failure retains its original success candidate for recovery'
    } finally {
        Set-Item -LiteralPath Function:\Save-Record -Value $script:productionSaveRecord
        [IO.File]::WriteAllText($script:releaseLockPath,'release')
        if(!$script:flowLocker.HasExited){[void]$script:flowLocker.WaitForExit(3000)}
        $script:flowLocker.Dispose()
    }
    $uncommittedDirectory=Join-Path $root 'upgrade-uncommitted-failure'
    [IO.Directory]::CreateDirectory($uncommittedDirectory)|Out-Null
    $script:request=[pscustomobject]@{ExecutionDirectory=$uncommittedDirectory;RequestId='fixture-not-committed'}
    $script:record=[ordered]@{State='Running';Success=$false;Pending=$true;UpdatedUtc='stale'}
    $script:businessActions=0;$script:db=$null;$gate=$null;$transaction=$null;$commitUncertain=$false;$claimed=$true;$Mode='Execute'
    Invoke-Expression ('try {throw "FixtureMigrationRejected"}'+$errorHandling)
    $saved=[IO.File]::ReadAllText((Join-Path $uncommittedDirectory 'status.json'))|ConvertFrom-Json
    Check ($saved.State -ceq 'Failed' -and !$saved.Success -and !$saved.Pending) 'Actual ADO outer catch keeps an ordinary uncommitted failure as Failed'
    Check ($script:businessActions -eq 0) 'An uncommitted ADO failure does not start a business action'
    [pscustomobject]@{checks=$checks.ToArray();fixture=$root;network='No SQL Server or SSH connections; child is a local compiled fixture'}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $root 'report.json') -Encoding UTF8
} catch {
    [pscustomobject]@{checks=$checks.ToArray();failure=$_.Exception.Message;fixture=$root}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $root 'failed-report.json') -Encoding UTF8
    throw
}
""";
}
