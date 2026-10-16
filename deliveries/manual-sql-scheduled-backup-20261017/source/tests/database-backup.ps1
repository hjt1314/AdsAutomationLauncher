#requires -Version 5.1
param([string]$OutputParent = [IO.Path]::GetTempPath())

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { throw 'Run this test in Windows PowerShell 5.1.' }
$repository = Split-Path -Parent $PSScriptRoot
$runnerPath = Join-Path $repository 'deployment\Invoke-DatabaseBackup.ps1'
$registrationPath = Join-Path $repository 'deployment\Register-DatabaseBackupTask.ps1'
$testRoot = Join-Path ([IO.Path]::GetFullPath($OutputParent)) ('database-backup-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $testRoot
$checks = New-Object 'Collections.Generic.List[string]'
$cases = New-Object 'Collections.Generic.List[object]'
$utf8 = New-Object Text.UTF8Encoding($false)

function Check([bool]$Pass, [string]$Message) {
    if (-not $Pass) { throw ('CHECK_FAILED: ' + $Message) }
    $script:checks.Add($Message)
}

function Test-Case([string]$Name, [scriptblock]$Body) {
    $before = $script:checks.Count
    try {
        & $Body
        $script:cases.Add([pscustomobject]@{ name = $Name; passed = $true; checks = $script:checks.Count - $before })
        Write-Output ('PASS ' + $Name)
    } catch {
        $script:cases.Add([pscustomobject]@{ name = $Name; passed = $false; checks = $script:checks.Count - $before; error = $_.Exception.Message; line = $_.InvocationInfo.ScriptLineNumber })
        Write-Output ('FAIL ' + $Name + ': ' + $_.Exception.Message)
    }
}

function New-Fixture([string]$Name) {
    $root = Join-Path $script:testRoot $Name
    $backup = Join-Path $root 'backup with spaces'
    $state = Join-Path $root 'state'
    $null = New-Item -ItemType Directory -Path $backup, $state
    $context = [pscustomobject]@{
        Root = $root; BackupDirectory = $backup; StateDirectory = $state
        FullId = 10; FullLsn = '100'; FullGuid = '10000000-0000-0000-0000-000000000010'
        NextId = 10; DataBytes = [long]1024; Calls = New-Object 'Collections.Generic.List[string]'
        Artifacts = @{}; BackupFailure = $false; VerifyFailure = $false; InspectFailure = $false
        HistoryDatabase = 'EDY_DEV'; HeaderDatabase = 'EDY_DEV'; HistoryCopyOnly = $false
        HeaderCopyOnly = $false; HistoryChecksums = $true; HeaderChecksums = $true
        HistoryDamaged = $false; HeaderDamaged = $false; HeaderBaseMismatch = $false
        HistoryBaseMismatch = $false; ChangeBaseAfterBackup = $false; ThrowSecret = 'SENSITIVE_FAKE_CONNECTION_STRING_DO_NOT_PERSIST'
    }
    $provider = [pscustomobject]@{
        GetMetadata = {
            $context.Calls.Add('GetMetadata')
            [pscustomobject]@{ ServerName = 'iZyuvp8t0uyqweZ\SQLEXPRESS'; DatabaseName = 'EDY_DEV'; DataBytes = $context.DataBytes; CurrentFullId = $context.FullId; CurrentFullLsn = $context.FullLsn; CurrentFullGuid = $context.FullGuid }
        }.GetNewClosure()
        Backup = {
            param($path, $type)
            $context.Calls.Add('Backup:' + $type)
            if (-not [IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -ne 0) { throw 'Backup must reserve a new empty file before SQL.' }
            if ($context.BackupFailure) { throw $context.ThrowSecret }
            [IO.File]::WriteAllText($path, 'ISOLATED_BACKUP_PLACEHOLDER:' + $type)
            $context.NextId++
            $id = $context.NextId
            $isFull = $type -eq 'Full'
            $checkpoint = if ($isFull) { [string]($id * 100) } else { [string]($id * 100 + 50) }
            $guid = ([Guid]::NewGuid()).ToString()
            $baseLsn = if ($isFull) { $null } else { $context.FullLsn }
            $baseGuid = if ($isFull) { $null } else { $context.FullGuid }
            $history = [pscustomobject]@{
                BackupSetId = $id; DatabaseName = $context.HistoryDatabase; Type = $(if ($isFull) { 'D' } else { 'I' })
                IsCopyOnly = $context.HistoryCopyOnly; HasChecksums = $context.HistoryChecksums; IsDamaged = $context.HistoryDamaged
                CheckpointLsn = $checkpoint; BackupSetGuid = $guid; DatabaseBackupLsn = $(if ($isFull) { '0' } else { $baseLsn })
                DifferentialBaseLsn = $baseLsn; DifferentialBaseGuid = $baseGuid; BackupSize = [long]64; Position = 1
            }
            $header = [pscustomobject]@{
                DatabaseName = $context.HeaderDatabase; BackupType = $(if ($isFull) { 1 } else { 5 })
                IsCopyOnly = $context.HeaderCopyOnly; HasBackupChecksums = $context.HeaderChecksums; IsDamaged = $context.HeaderDamaged
                CheckpointLSN = $checkpoint; BackupSetGUID = $guid; DatabaseBackupLSN = $(if ($isFull) { '0' } else { $baseLsn })
                DifferentialBaseLSN = $baseLsn; DifferentialBaseGUID = $baseGuid; Position = 1
            }
            if ($context.HeaderBaseMismatch) { $header.DifferentialBaseLSN = '999999' }
            if ($context.HistoryBaseMismatch) { $history.DifferentialBaseGuid = '99999999-9999-9999-9999-999999999999' }
            $context.Artifacts[$path] = [pscustomobject]@{ History = $history; Header = $header }
            if ($isFull) { $context.FullId = $id; $context.FullLsn = $checkpoint; $context.FullGuid = $guid }
            if ($context.ChangeBaseAfterBackup) { $context.FullId = 999; $context.FullLsn = '999999'; $context.FullGuid = '99999999-9999-9999-9999-999999999999' }
        }.GetNewClosure()
        Verify = {
            param($path)
            $context.Calls.Add('Verify')
            if (-not $context.Artifacts.ContainsKey($path)) { throw 'Unknown fixture backup.' }
            if ($context.VerifyFailure) { throw $context.ThrowSecret }
        }.GetNewClosure()
        Inspect = {
            param($path)
            $context.Calls.Add('Inspect')
            if ($context.InspectFailure) { throw $context.ThrowSecret }
            $context.Artifacts[$path]
        }.GetNewClosure()
        Dispose = { $context.Calls.Add('Dispose') }.GetNewClosure()
    }
    [pscustomobject]@{ Context = $context; Provider = $provider; BackupDirectory = $backup; StateDirectory = $state; Root = $root }
}

function Invoke-Fixture($Fixture, [string]$Mode = 'Auto', [string]$Time = '2026-10-16T17:00:00Z', [long]$FreeBytes = 100000, [long]$MinimumReserveBytes = 100) {
    $free = $FreeBytes
    $freeProvider = { param($directory) $free }.GetNewClosure()
    Invoke-DatabaseBackupRun -Mode $Mode -BackupDirectory $Fixture.BackupDirectory -StateDirectory $Fixture.StateDirectory -NowUtc ([DateTimeOffset]::Parse($Time)) -Provider $Fixture.Provider -FreeBytesProvider $freeProvider -MinimumReserveBytes $MinimumReserveBytes
}

function Get-Events($Fixture) {
    @(Get-ChildItem -LiteralPath $Fixture.StateDirectory -File -Filter '*.json' | Where-Object { $_.Name -match '-(started|succeeded|failed|skipped)\.json$' } | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Name = $_.Name; Value = ([IO.File]::ReadAllText($_.FullName) | ConvertFrom-Json) } })
}

function Snapshot-Events($Fixture) {
    $snapshot = @{}
    foreach ($event in @(Get-Events $Fixture)) { $snapshot[$event.Path] = (Get-FileHash -LiteralPath $event.Path -Algorithm SHA256).Hash }
    $snapshot
}

function Check-PreservedEvents($Before) {
    foreach ($path in $Before.Keys) {
        Check ([IO.File]::Exists($path)) ('Prior event retained: ' + [IO.Path]::GetFileName($path))
        Check ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ceq $Before[$path]) ('Prior event bytes immutable: ' + [IO.Path]::GetFileName($path))
    }
}

function Check-SafeFailure($Fixture, $Result) {
    Check ($Result.Status -eq 'Failed' -and -not $Result.Success -and -not $Result.Verified) 'Failure does not claim success or verification'
    Check (-not [string]::IsNullOrWhiteSpace([string]$Result.Code)) 'Failure includes a stable nonempty code'
    $text = ($Result | ConvertTo-Json -Depth 15) + (@(Get-Events $Fixture) | ForEach-Object { [IO.File]::ReadAllText($_.Path) })
    Check (-not ($text -like ('*' + $Fixture.Context.ThrowSecret + '*'))) 'Exception detail and fake credentials are not persisted'
    Check (@(Get-Events $Fixture | Where-Object { $_.Name -match '-failed\.json$' }).Count -gt 0) 'Failure appends a terminal event'
}

. $runnerPath

$providerClrEvidence = [ordered]@{ actualSourcePrefixExecuted = $false; connectionCreationExcluded = $false; connectionOpenExcluded = $false; applicationName = $null; persistSecurityInfo = $null; initialCatalog = $null; oldAssignmentRejected = $false; oldAssignmentExceptionType = $null }
Test-Case 'actual provider builder prefix uses real CLR without creating a connection' {
    $f = New-Fixture 'provider-clr-prefix'
    $configurationPath = Join-Path $f.Root 'isolated-sql-runner.json'
    [IO.File]::WriteAllText($configurationPath, '{"ConnectionString":"Server=fixture.invalid;Initial Catalog=EDY_DEV;Integrated Security=true;Persist Security Info=true;Application Name=Original fixture;"}', $script:utf8)
    $tokens = $null; $parseErrors = $null
    $sourceAst = [Management.Automation.Language.Parser]::ParseFile($script:runnerPath, [ref]$tokens, [ref]$parseErrors)
    Check ($parseErrors.Count -eq 0) 'Production provider source parses before CLR prefix extraction'
    $providerFunction = @($sourceAst.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'New-DatabaseBackupProvider' }, $true))
    Check ($providerFunction.Count -eq 1) 'Exactly one actual production provider function is selected'
    $statements = @($providerFunction[0].Body.EndBlock.Statements)
    $connectionIndex = -1
    for ($index = 0; $index -lt $statements.Count; $index++) {
        $statement = $statements[$index]
        if ($statement -is [Management.Automation.Language.AssignmentStatementAst] -and $statement.Left -is [Management.Automation.Language.VariableExpressionAst] -and $statement.Left.VariablePath.UserPath -eq 'connection') { $connectionIndex = $index; break }
    }
    Check ($connectionIndex -gt 0) 'Prefix stops immediately before the actual connection assignment'
    $prefix = $providerFunction[0].Body.ParamBlock.Extent.Text + "`n" + (($statements[0..($connectionIndex - 1)] | ForEach-Object { $_.Extent.Text }) -join "`n")
    $prefixBlock = [scriptblock]::Create($prefix + "`nreturn ,`$builder")
    $hasConnectionType = @($prefixBlock.Ast.FindAll({ param($node) $node -is [Management.Automation.Language.TypeExpressionAst] -and $node.TypeName.FullName -eq 'Data.SqlClient.SqlConnection' }, $true)).Count -ne 0
    $hasOpen = @($prefixBlock.Ast.FindAll({ param($node) $node -is [Management.Automation.Language.InvokeMemberExpressionAst] -and $node.Member.Value -eq 'Open' }, $true)).Count -ne 0
    Check (-not $hasConnectionType -and -not $hasOpen) 'Actual extracted prefix contains no SqlConnection construction or Open call'
    $script:providerClrEvidence.connectionCreationExcluded = -not $hasConnectionType
    $script:providerClrEvidence.connectionOpenExcluded = -not $hasOpen
    $builder = & $prefixBlock -ConfigurationPath $configurationPath
    $script:providerClrEvidence.actualSourcePrefixExecuted = $true
    Check ($builder -is [Data.SqlClient.SqlConnectionStringBuilder]) 'Actual provider prefix constructs the real CLR SqlConnectionStringBuilder'
    $script:providerClrEvidence.applicationName = $builder.get_ApplicationName()
    $script:providerClrEvidence.persistSecurityInfo = $builder.get_PersistSecurityInfo()
    $script:providerClrEvidence.initialCatalog = $builder.get_InitialCatalog()
    Check ($builder.get_ApplicationName() -eq 'AdsLauncher Scheduled Database Backup') 'Actual CLR application name equals the production backup identity'
    Check ($builder.get_PersistSecurityInfo() -eq $false) 'Actual CLR PersistSecurityInfo assignment clears the fixture true value'
    Check ($builder.get_InitialCatalog() -ceq 'EDY_DEV') 'Actual CLR initial catalog remains the approved database'
    $oldPrefix = $prefix.Replace('$builder.set_ApplicationName(''AdsLauncher Scheduled Database Backup'')', '$builder.ApplicationName = ''AdsLauncher Scheduled Database Backup''')
    Check ($oldPrefix -cne $prefix) 'Regression variant changes only the actual application-name setter back to the original assignment'
    $rejected = $false; $failureType = $null; $failureMessage = ''
    try { $null = & ([scriptblock]::Create($oldPrefix + "`nreturn ,`$builder")) -ConfigurationPath $configurationPath } catch {
        $rejected = $true; $failure = $_.Exception
        while ($failure.InnerException) { $failure = $failure.InnerException }
        $failureType = $failure.GetType().FullName; $failureMessage = $failure.Message
    }
    $script:providerClrEvidence.oldAssignmentRejected = $rejected
    $script:providerClrEvidence.oldAssignmentExceptionType = $failureType
    Check ($rejected -and $failureType -eq 'System.ArgumentException' -and $failureMessage.Contains('ApplicationName')) 'Original application-name assignment reproduces the real unsupported-keyword failure'
}

Test-Case 'auto full then same-day differential and immutable records' {
    $f = New-Fixture 'auto-day'
    $first = Invoke-Fixture $f
    Check ($first.Status -eq 'Succeeded' -and $first.Success -and $first.Verified) 'First auto backup is verified success'
    Check ($first.BackupType -eq 'Full' -and $first.DaySingapore -eq '2026-10-17') 'No verified base chooses full using Singapore date'
    Check ([IO.File]::Exists($first.BackupPath)) 'Verified full points to a real fixture file'
    Check ($f.Context.Calls.IndexOf('Verify') -gt $f.Context.Calls.IndexOf('Backup:Full')) 'Verify follows actual backup invocation'
    Check ($f.Context.Calls.IndexOf('Inspect') -gt $f.Context.Calls.IndexOf('Verify')) 'Header and history inspection follow VERIFYONLY'
    $before = Snapshot-Events $f
    Check ($before.Count -eq 2) 'Full run writes separate started and succeeded events'
    $fullHash = (Get-FileHash -LiteralPath $first.BackupPath).Hash
    $second = Invoke-Fixture $f -Time '2026-10-16T19:00:00Z'
    Check ($second.Status -eq 'Succeeded' -and $second.Verified -and $second.BackupType -eq 'Differential') 'Same Singapore day uses verified differential base'
    Check ([string]$second.BaseBackupSetId -eq [string]$first.BackupSetId) 'Differential result identifies the verified base backup set'
    Check ($second.BackupPath -ne $first.BackupPath) 'Differential uses a new unique backup path'
    Check ((Get-FileHash -LiteralPath $first.BackupPath).Hash -ceq $fullHash) 'Later differential does not replace full file'
    Check-PreservedEvents $before
    Check (@(Get-Events $f).Count -eq 4) 'Second run appends exactly two more events'
}

Test-Case 'Singapore midnight crosses before UTC day' {
    $f = New-Fixture 'singapore-midnight'
    $first = Invoke-Fixture $f -Time '2026-10-16T15:59:59Z'
    $second = Invoke-Fixture $f -Time '2026-10-16T16:00:00Z'
    Check ($first.DaySingapore -eq '2026-10-16' -and $second.DaySingapore -eq '2026-10-17') 'Singapore midnight is evaluated at UTC 16:00'
    Check ($first.BackupType -eq 'Full' -and $second.BackupType -eq 'Full') 'New Singapore day creates a fresh full on the same UTC date'
    $third = Invoke-Fixture $f -Time '2026-10-17T00:01:00Z'
    Check ($third.BackupType -eq 'Differential' -and $third.DaySingapore -eq '2026-10-17') 'UTC midnight alone does not trigger another full'
}

Test-Case 'external ordinary full forces auto rebuild' {
    $f = New-Fixture 'external-base'
    $first = Invoke-Fixture $f
    $before = Snapshot-Events $f
    $f.Context.FullId = 900; $f.Context.FullLsn = '90000'; $f.Context.FullGuid = '90000000-0000-0000-0000-000000000900'
    $second = Invoke-Fixture $f -Time '2026-10-16T19:00:00Z'
    Check ($second.Status -eq 'Succeeded' -and $second.BackupType -eq 'Full') 'Auto rebuilds full after external base change'
    Check ($second.Code -eq 'BaseChangedRebuild') 'External base rebuild has explicit code'
    Check ([string]$second.BackupSetId -ne [string]$first.BackupSetId) 'External base rebuild creates a new verified backup set'
    Check-PreservedEvents $before
}

Test-Case 'explicit differential refuses missing changed and absent-file bases' {
    $missing = New-Fixture 'diff-no-base'
    $result = Invoke-Fixture $missing -Mode 'Differential'
    Check-SafeFailure $missing $result
    Check (@($missing.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq 0) 'Explicit differential without managed base never invokes SQL backup'
    $changed = New-Fixture 'diff-changed-base'
    $null = Invoke-Fixture $changed
    $count = @($changed.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count
    $changed.Context.FullLsn = 'changed'
    $result = Invoke-Fixture $changed -Mode 'Differential' -Time '2026-10-16T19:00:00Z'
    Check-SafeFailure $changed $result
    Check (@($changed.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq $count) 'Explicit differential after base change does not fall back silently'
    $absent = New-Fixture 'diff-absent-file'
    $full = Invoke-Fixture $absent
    Move-Item -LiteralPath $full.BackupPath -Destination ($full.BackupPath + '.retained')
    $result = Invoke-Fixture $absent -Mode 'Differential' -Time '2026-10-16T19:00:00Z'
    Check-SafeFailure $absent $result
    Check (@($absent.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq 1) 'Explicit differential with missing file never invokes another backup'
}

Test-Case 'held lock skips without SQL and released lock recovers' {
    $f = New-Fixture 'lock'
    $lock = [IO.File]::Open((Join-Path $f.StateDirectory 'backup.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try { $result = Invoke-Fixture $f } finally { $lock.Dispose() }
    Check ($result.Status -eq 'Skipped' -and -not $result.Success -and -not $result.Verified) 'Held lock returns a non-success skipped result'
    Check (@($f.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq 0) 'Overlap never invokes SQL backup'
    Check (@(Get-Events $f | Where-Object { $_.Name -match '-skipped\.json$' }).Count -eq 1) 'Overlap appends one skipped event'
    $result = Invoke-Fixture $f
    Check ($result.Status -eq 'Succeeded') 'A later run recovers after exact lock handle is released'
}

Test-Case 'space boundary enforces data plus reserve' {
    $f = New-Fixture 'space-low'
    $result = Invoke-Fixture $f -FreeBytes 3071 -MinimumReserveBytes 100
    Check-SafeFailure $f $result
    Check (@($f.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq 0) 'Below data plus twice-data reserve never invokes backup'
    Check (@(Get-ChildItem -LiteralPath $f.BackupDirectory -File).Count -eq 0) 'Space refusal does not reserve a backup artifact'
    $edge = New-Fixture 'space-exact'
    $result = Invoke-Fixture $edge -FreeBytes 3072 -MinimumReserveBytes 100
    Check ($result.Status -eq 'Succeeded') 'Exact required free-space boundary is accepted'
    $minimum = New-Fixture 'space-minimum'
    $result = Invoke-Fixture $minimum -FreeBytes 5023 -MinimumReserveBytes 4000
    Check-SafeFailure $minimum $result
    Check (@($minimum.Context.Calls | Where-Object { $_ -like 'Backup:*' }).Count -eq 0) 'Configured minimum reserve dominates when larger than twice data'
}

Test-Case 'verify failure never establishes differential base and leaves evidence' {
    $f = New-Fixture 'verify-failure'
    $f.Context.VerifyFailure = $true
    $result = Invoke-Fixture $f
    Check-SafeFailure $f $result
    Check ([IO.File]::Exists($result.BackupPath)) 'Failed verification retains backup artifact for diagnosis'
    Check (@($f.Context.Calls | Where-Object { $_ -eq 'Inspect' }).Count -eq 0) 'VERIFYONLY failure cannot advance to header acceptance'
    $before = Snapshot-Events $f
    $f.Context.VerifyFailure = $false
    $second = Invoke-Fixture $f -Time '2026-10-16T19:00:00Z'
    Check ($second.Status -eq 'Succeeded' -and $second.BackupType -eq 'Full') 'Next auto run performs full after unverified prior backup'
    Check ($second.BackupPath -ne $result.BackupPath) 'Recovery preserves failed artifact and uses new path'
    Check-PreservedEvents $before
}

Test-Case 'backup and inspect failures are safe terminal records' {
    foreach ($stage in @('BackupFailure', 'InspectFailure')) {
        $f = New-Fixture ('failure-' + $stage)
        $f.Context.$stage = $true
        $result = Invoke-Fixture $f
        Check-SafeFailure $f $result
        Check (@($f.Context.Calls | Where-Object { $_ -eq 'Dispose' }).Count -eq 1) ($stage + ' disposes provider once')
    }
}

Test-Case 'metadata verification rejects wrong database copy-only checksums and damage' {
    foreach ($field in @('HistoryDatabase', 'HeaderDatabase', 'HistoryCopyOnly', 'HeaderCopyOnly', 'HistoryChecksums', 'HeaderChecksums', 'HistoryDamaged', 'HeaderDamaged')) {
        $f = New-Fixture ('invalid-' + $field)
        switch -Regex ($field) {
            'Database$' { $f.Context.$field = 'OTHER_DATABASE'; break }
            'Checksums$' { $f.Context.$field = $false; break }
            default { $f.Context.$field = $true }
        }
        $result = Invoke-Fixture $f
        Check-SafeFailure $f $result
    }
}

Test-Case 'base chain races and differential headers cannot be marked verified' {
    $full = New-Fixture 'full-base-race'
    $full.Context.ChangeBaseAfterBackup = $true
    $result = Invoke-Fixture $full
    Check-SafeFailure $full $result
    foreach ($field in @('HeaderBaseMismatch', 'HistoryBaseMismatch')) {
        $f = New-Fixture ('diff-' + $field)
        $null = Invoke-Fixture $f
        $f.Context.$field = $true
        $result = Invoke-Fixture $f -Time '2026-10-16T19:00:00Z'
        Check-SafeFailure $f $result
        Check ($result.BackupType -eq 'Differential') ($field + ' is tested after the differential SQL path')
    }
}

# These sentinels make accidental use of the operating-system scheduler fail closed.
function Get-ScheduledTask { throw 'ISOLATION_FAILURE: attempted a real scheduled-task query.' }
function Register-ScheduledTask { throw 'ISOLATION_FAILURE: attempted a real scheduled-task registration.' }
function Export-ScheduledTask { throw 'ISOLATION_FAILURE: attempted a real scheduled-task export.' }
. $registrationPath

function New-RegistrationFixture([string]$Name) {
    $fixture = New-Fixture $Name
    $path = Join-Path $fixture.Root 'backup script & space.ps1'
    [IO.File]::WriteAllText($path, '# isolated non-executable fixture', $script:utf8)
    $state = [pscustomobject]@{ Xml = $null; ReadCount = 0; RegisterCount = 0; WrongReadback = $false; Failure = $false; LastName = $null; LastPath = $null }
    $adapter = [pscustomobject]@{
        Read = {
            param($name, $path)
            $state.ReadCount++
            $state.Xml
        }.GetNewClosure()
        Register = {
            param($name, $path, $xml)
            $state.RegisterCount++
            $state.LastName = $name; $state.LastPath = $path
            if ($state.Failure) { throw 'SENSITIVE_FAKE_SCHEDULER_CREDENTIAL_DO_NOT_PERSIST' }
            $state.Xml = if ($state.WrongReadback) { $xml.Replace('PT2H', 'PT4H') } else { $xml }
        }.GetNewClosure()
    }
    [pscustomobject]@{ Fixture = $fixture; ScriptPath = $path; State = $state; Adapter = $adapter }
}

function Invoke-Registration($Registration, [string]$Time = '2026-10-17T03:00:00+08:00') {
    Register-DatabaseBackupSchedule -TaskName 'AdsLauncher.DatabaseBackup.EDY_DEV' -TaskPath '\' -ScriptPath $Registration.ScriptPath -StateDirectory $Registration.Fixture.StateDirectory -StartAfterMinutes 2 -Now ([DateTimeOffset]::Parse($Time)) -TaskAdapter $Registration.Adapter
}

Test-Case 'task XML is escaped and scheduler safety settings are explicit' {
    $r = New-RegistrationFixture 'task-xml'
    $xml = New-DatabaseBackupTaskXml -ScriptPath $r.ScriptPath -StartAt ([DateTimeOffset]::Parse('2026-10-17T03:02:00+08:00'))
    [xml]$document = $xml
    Check ($document.Task.Actions.Exec.Arguments.Contains('"' + $r.ScriptPath + '" -Mode Auto')) 'Task action quotes and XML-escapes the exact script path'
    Check ($document.Task.Actions.Exec.Command -ieq (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe')) 'Task executes the native Windows PowerShell path'
    Check ($document.Task.Principals.Principal.UserId -eq 'S-1-5-18' -and $document.SelectNodes('//*[local-name()="LogonType"]').Count -eq 0) 'Task uses SYSTEM with schema-valid inferred service-account logon'
    Check ($document.Task.Settings.MultipleInstancesPolicy -eq 'IgnoreNew') 'Task scheduler refuses overlapping instances'
    Check ($document.Task.Triggers.TimeTrigger.Repetition.Interval -eq 'PT2H') 'Task repeats every two hours'
    Check ($document.Task.Settings.ExecutionTimeLimit -eq 'PT0S' -and $document.Task.Settings.AllowHardTerminate -eq 'false') 'Scheduler does not time-limit or hard-terminate an active backup'
    Check ($document.Task.Triggers.TimeTrigger.StartBoundary -eq '2026-10-17T03:02:00+08:00') 'First run is scheduled with explicit offset'
    Check ($document.Task.Settings.StartWhenAvailable -eq 'true' -and $document.Task.Settings.Hidden -eq 'true') 'Missed schedule can run quietly when available'
}

$nativeComEvidence = [ordered]@{ attempted = $true; generatedAccepted = $false; principal = $null; logonType = $null; invalidVariantRejected = $false; invalidVariantHResult = $null; realTaskRegistered = $false }
Test-Case 'native Task Scheduler COM accepts generated XML and rejects the old invalid logon value' {
    $r = New-RegistrationFixture 'task-native-schema'
    $xml = New-DatabaseBackupTaskXml -ScriptPath $r.ScriptPath -StartAt ([DateTimeOffset]::Parse('2026-10-17T03:02:00+08:00'))
    $service = $null; $definition = $null; $invalid = $null
    try {
        $service = New-Object -ComObject 'Schedule.Service'
        $definition = $service.NewTask(0)
        $definition.XmlText = $xml
        $script:nativeComEvidence.generatedAccepted = $true
        $script:nativeComEvidence.principal = [string]$definition.Principal.UserId
        $script:nativeComEvidence.logonType = [int]$definition.Principal.LogonType
        Check ($script:nativeComEvidence.principal -in @('SYSTEM', 'NT AUTHORITY\SYSTEM', 'S-1-5-18')) 'Native schema preserves the SYSTEM principal'
        Check ($script:nativeComEvidence.logonType -eq 5) 'Native schema infers TASK_LOGON_SERVICE_ACCOUNT value 5'
        Check ((Get-DatabaseBackupTaskSignature $definition.XmlText) -ceq (Get-DatabaseBackupTaskSignature $xml)) 'Native XML round trip preserves the idempotence signature'
        $invalidXml = $xml.Replace('</UserId>', '</UserId><LogonType>ServiceAccount</LogonType>')
        $invalid = $service.NewTask(0)
        try { $invalid.XmlText = $invalidXml } catch {
            $script:nativeComEvidence.invalidVariantRejected = $true
            $failure = $_.Exception
            while ($failure.InnerException) { $failure = $failure.InnerException }
            $script:nativeComEvidence.invalidVariantHResult = [Convert]::ToString([int]$failure.HResult, 16).ToUpperInvariant()
        }
        Check ($script:nativeComEvidence.invalidVariantRejected) 'Native schema rejects the prior ServiceAccount XML value'
        Check ($script:nativeComEvidence.invalidVariantHResult -eq '80041318') 'Prior invalid value reproduces Task Scheduler schema error 80041318'
    } finally {
        foreach ($com in @($invalid, $definition, $service)) { if ($null -ne $com -and [Runtime.InteropServices.Marshal]::IsComObject($com)) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) } }
    }
}

Test-Case 'same task definition is idempotent despite a later first-run calculation' {
    $r = New-RegistrationFixture 'task-idempotent'
    $first = Invoke-Registration $r
    Check ($first.Status -eq 'Registered' -and $r.State.RegisterCount -eq 1 -and $r.State.ReadCount -eq 2) 'New task is registered once and independently read back'
    Check ($r.State.LastName -eq 'AdsLauncher.DatabaseBackup.EDY_DEV' -and $r.State.LastPath -eq '\') 'Registration targets the exact approved task identity'
    $xmlBefore = $r.State.Xml
    $eventsBefore = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $r.Fixture.StateDirectory -Filter 'registration-*.json' -File)) { $eventsBefore[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName).Hash }
    $second = Invoke-Registration $r -Time '2026-10-17T09:00:00+08:00'
    Check ($second.Status -eq 'AlreadyExists' -and $second.Code -eq 'Unchanged') 'Identical definition returns explicit no-op'
    Check ($r.State.RegisterCount -eq 1 -and $r.State.Xml -ceq $xmlBefore) 'Idempotent call does not rewrite the task XML'
    Check ($second.FirstStart -eq '2026-10-17T03:02:00+08:00') 'No-op reports the original actual schedule start'
    Check-PreservedEvents $eventsBefore
    Check (@(Get-ChildItem -LiteralPath $r.Fixture.StateDirectory -Filter 'registration-*.json' -File).Count -eq 2) 'Each registration attempt appends its own audit file'
}

# Actual Export-ScheduledTask output captured read-only on 57 at 2026-10-16T18:30:20Z.
# This embedded fixture never queries the server or executes its task action.
$realExportXml = @'
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>EDY_DEV daily full and two-hour differential database backup.</Description>
    <URI>\AdsLauncher.DatabaseBackup.EDY_DEV</URI>
  </RegistrationInfo>
  <Principals>
    <Principal id="BackupSystem">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <AllowHardTerminate>false</AllowHardTerminate>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Hidden>true</Hidden>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <StartWhenAvailable>true</StartWhenAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
  </Settings>
  <Triggers>
    <TimeTrigger>
      <StartBoundary>2026-10-17T02:31:56+08:00</StartBoundary>
      <Repetition>
        <Interval>PT2H</Interval>
      </Repetition>
    </TimeTrigger>
  </Triggers>
  <Actions Context="BackupSystem">
    <Exec>
      <Command>C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe</Command>
      <Arguments>-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "D:\AdsLauncherServer\scripts\Invoke-DatabaseBackup.ps1" -Mode Auto</Arguments>
      <WorkingDirectory>D:\AdsLauncherServer\scripts</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
'@

function Get-AdaptedRealExport($Registration) {
    [xml]$document = $script:realExportXml
    $document.Task.Actions.Exec.Command = [string](Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe')
    $document.Task.Actions.Exec.Arguments = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $Registration.ScriptPath + '" -Mode Auto'
    $document.Task.Actions.Exec.WorkingDirectory = [IO.Path]::GetDirectoryName($Registration.ScriptPath)
    $document.OuterXml
}

function Edit-ExportSetting([string]$Xml, [string]$Path, [string]$Value, [switch]$Remove) {
    [xml]$document = $Xml
    $namespace = New-Object Xml.XmlNamespaceManager($document.NameTable)
    $namespace.AddNamespace('t', 'http://schemas.microsoft.com/windows/2004/02/mit/task')
    $segments = $Path.Split('/')
    $query = '/t:Task/' + (($segments | ForEach-Object { 't:' + $_ }) -join '/')
    $node = $document.SelectSingleNode($query, $namespace)
    if ($Remove) {
        if ($null -eq $node) { throw ('Missing fixture node: ' + $Path) }
        [void]$node.ParentNode.RemoveChild($node)
    } else {
        if ($null -eq $node) {
            $parentPath = '/t:Task/' + (($segments[0..($segments.Length - 2)] | ForEach-Object { 't:' + $_ }) -join '/')
            $parent = $document.SelectSingleNode($parentPath, $namespace)
            $node = $document.CreateElement($segments[-1], $document.DocumentElement.NamespaceURI)
            [void]$parent.AppendChild($node)
        }
        $node.InnerText = $Value
    }
    $document.OuterXml
}

Test-Case 'actual server export with omitted schema defaults remains idempotent' {
    $expected = New-DatabaseBackupTaskXml -ScriptPath 'D:\AdsLauncherServer\scripts\Invoke-DatabaseBackup.ps1' -StartAt ([DateTimeOffset]::Parse('2026-10-17T02:32:18+08:00'))
    Check ((Get-DatabaseBackupTaskSignature $realExportXml) -ceq (Get-DatabaseBackupTaskSignature $expected)) 'Actual server export matches generated definition despite omitted defaults'
    $r = New-RegistrationFixture 'task-real-export'
    $r.State.Xml = Get-AdaptedRealExport $r
    $result = Invoke-Registration $r
    Check ($result.Status -eq 'AlreadyExists' -and $result.Code -eq 'Unchanged') 'Actual export shape is recognized as an existing equivalent task'
    Check ($r.State.RegisterCount -eq 0 -and $result.FirstStart -eq '2026-10-17T02:31:56+08:00') 'Actual export is preserved without changing its original first start'
}

Test-Case 'explicit non-default values still conflict for all six normalized settings' {
    $different = [ordered]@{ RunOnlyIfNetworkAvailable = 'true'; AllowStartOnDemand = 'false'; Enabled = 'false'; RunOnlyIfIdle = 'true'; WakeToRun = 'true'; Priority = '6' }
    foreach ($name in $different.Keys) {
        $r = New-RegistrationFixture ('task-export-nondefault-' + $name)
        $baseline = Get-AdaptedRealExport $r
        $r.State.Xml = Edit-ExportSetting -Xml $baseline -Path ('Settings/' + $name) -Value $different[$name]
        Check ((Get-DatabaseBackupTaskSignature $r.State.Xml) -cne (Get-DatabaseBackupTaskSignature $baseline)) ($name + ' non-default value changes the task signature')
        $result = Invoke-Registration $r
        Check ($result.Status -eq 'Failed' -and $result.Code -eq 'TaskDefinitionConflict' -and $r.State.RegisterCount -eq 0) ($name + ' non-default export is refused without replacement')
    }
}

Test-Case 'missing explicit protections are not treated as schema defaults' {
    foreach ($path in @('Settings/AllowHardTerminate', 'Settings/MultipleInstancesPolicy', 'Settings/ExecutionTimeLimit', 'Settings/StartWhenAvailable', 'Settings/Hidden', 'Settings/IdleSettings/StopOnIdleEnd', 'Settings/IdleSettings/RestartOnIdle', 'Principals/Principal/RunLevel')) {
        $r = New-RegistrationFixture ('task-export-missing-' + $path.Replace('/', '-'))
        $baseline = Get-AdaptedRealExport $r
        $r.State.Xml = Edit-ExportSetting -Xml $baseline -Path $path -Remove
        Check ((Get-DatabaseBackupTaskSignature $r.State.Xml) -cne (Get-DatabaseBackupTaskSignature $baseline)) ($path + ' absence changes the protected definition')
        $result = Invoke-Registration $r
        Check ($result.Status -eq 'Failed' -and $result.Code -eq 'TaskDefinitionConflict' -and $r.State.RegisterCount -eq 0) ($path + ' absence is refused without replacement')
    }
}

Test-Case 'conflicting task definitions are refused without replacement' {
    foreach ($mutation in @('interval', 'principal', 'timeout', 'overlap', 'action')) {
        $r = New-RegistrationFixture ('task-conflict-' + $mutation)
        $null = Invoke-Registration $r
        switch ($mutation) {
            'interval' { $r.State.Xml = $r.State.Xml.Replace('PT2H', 'PT4H') }
            'principal' { $r.State.Xml = $r.State.Xml.Replace('S-1-5-18', 'S-1-5-19') }
            'timeout' { $r.State.Xml = $r.State.Xml.Replace('PT0S', 'PT1H') }
            'overlap' { $r.State.Xml = $r.State.Xml.Replace('IgnoreNew', 'Parallel') }
            'action' { $r.State.Xml = $r.State.Xml.Replace('-Mode Auto', '-Mode Full') }
        }
        $before = $r.State.Xml
        $result = Invoke-Registration $r
        Check ($result.Status -eq 'Failed' -and $result.Code -eq 'TaskDefinitionConflict') ($mutation + ' conflict fails explicitly')
        Check ($r.State.RegisterCount -eq 1 -and $r.State.Xml -ceq $before) ($mutation + ' conflict never replaces the existing task')
    }
}

Test-Case 'registration readback and provider failures remain audit failures' {
    $r = New-RegistrationFixture 'task-bad-readback'
    $r.State.WrongReadback = $true
    $result = Invoke-Registration $r
    Check ($result.Status -eq 'Failed' -and $result.Code -eq 'TaskReadbackMismatch') 'Readback mismatch cannot be reported as registered'
    $r = New-RegistrationFixture 'task-provider-failure'
    $r.State.Failure = $true
    $result = Invoke-Registration $r
    Check ($result.Status -eq 'Failed') 'Scheduler provider exception becomes a failed result'
    $all = ($result | ConvertTo-Json -Depth 8) + ([IO.File]::ReadAllText((Get-ChildItem -LiteralPath $r.Fixture.StateDirectory -Filter 'registration-*.json' -File | Select-Object -First 1).FullName))
    Check (-not $all.Contains('SENSITIVE_FAKE_SCHEDULER_CREDENTIAL_DO_NOT_PERSIST')) 'Registration audit does not persist provider exception content'
}

$report = [ordered]@{
    powershell = $PSVersionTable.PSVersion.ToString(); fixtureRoot = $testRoot; runnerSha256 = (Get-FileHash -LiteralPath $runnerPath).Hash
    registrationSha256 = (Get-FileHash -LiteralPath $registrationPath).Hash
    nativeTaskXml = $nativeComEvidence
    providerClr = $providerClrEvidence
    serverExportFixture = 'Embedded read-only Export-ScheduledTask XML captured 2026-10-16T18:30:20Z; no diagnostic file required at run time.'
    checks = $checks.Count; cases = $cases.ToArray(); results = $checks.ToArray()
    realDatabaseConnected = $false; realTaskRegistered = $false; permanentlyDeletedFiles = $false
    retainedArtifactsReason = 'All uniquely created fixtures are retained for evidence; no permanent cleanup.'
}
[IO.File]::WriteAllText((Join-Path $testRoot 'report.json'), ($report | ConvertTo-Json -Depth 12), $utf8)
Write-Output ('REPORT=' + (Join-Path $testRoot 'report.json'))
if (@($cases | Where-Object { -not $_.passed }).Count -gt 0) { throw ('Database backup tests failed: ' + @($cases | Where-Object { -not $_.passed }).Count + ' case(s).') }
Write-Output ('PASS: ' + $checks.Count + ' actual Windows PowerShell 5.1 checks; ' + $testRoot)
