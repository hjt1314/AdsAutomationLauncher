namespace AdsAutomationLauncher.Services;

/// <summary>默认独立归档旧日志；Agent 显式选择保留策略时才永久删除已退出批次。</summary>
internal static class RemoteRuntimeLogCleanup
{
    // 追加在发布执行器的 try/catch/finally 之后，清理启动失败不能进入业务回滚。
    internal const string LaunchScript = """

if ($deploymentSucceeded -and $request.Backend) {
    $cleanupStatus = Join-Path $runDirectory 'cleanup-status.json'
    try {
        $cleanupFile = Join-Path $runDirectory 'cleanup-runtime-logs.ps1'
        Assert-SafeTree $cleanupFile
        Assert-SafeTree $cleanupStatus
        $queued = @{ State = 'Queued'; UpdatedUtc = [DateTime]::UtcNow.ToString('o'); Message = '等待后台归档超过 72 小时未写入的已退出进程日志。' }
        [IO.File]::WriteAllText($cleanupStatus, (ConvertTo-Json $queued), [Text.UTF8Encoding]::new($false))
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $command = '"' + $powershell + '" -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $cleanupFile + '"'
        $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{
            ShowWindow = [uint16]0; CreateFlags = [uint32]0x01000000
        }
        $created = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
            CommandLine = $command; CurrentDirectory = $runDirectory; ProcessStartupInformation = $startup
        } -ErrorAction Stop
        if ($created.ReturnValue -ne 0) { throw ('启动日志清理子任务失败，WMI 返回码：' + $created.ReturnValue) }
    } catch {
        try {
            Assert-SafeTree $cleanupStatus
            $failed = @{ State = 'Failed'; UpdatedUtc = [DateTime]::UtcNow.ToString('o'); Message = $_.Exception.Message }
            [IO.File]::WriteAllText($cleanupStatus, (ConvertTo-Json $failed), [Text.UTF8Encoding]::new($false))
        } catch { [Console]::Error.WriteLine('无法保存日志清理启动错误：' + $_.Exception.Message) }
    }
}

""";

    internal const string CleanupFunctions = """
function Runtime-EvidenceHash([string]$text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','') }
    finally { $sha.Dispose() }
}
function Write-RuntimeObservation([string]$path, $value) {
    Assert-SafeTree $path
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $value -Depth 5))
    $stream = [IO.File]::Open($path, 'Create', 'Write', 'None')
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Read-RuntimeObservation([string]$path) {
    Assert-SafeTree $path
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    try {
        if ((Get-Item -LiteralPath $path -Force).Length -gt 16384) { return $null }
        return (Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
    } catch { return $null }
}
function Invoke-RuntimeCleanup([string]$stageRoot, [string]$dll, [DateTime]$cutoff, [bool]$purge) {
    Assert-SafeTree $stageRoot
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($dll.Replace('/','\').ToUpperInvariant()))).Replace('-','') }
    finally { $algorithm.Dispose() }
    $runtimeRoot = Resolve-PackagePath $stageRoot ('runtime\' + $key)
    $archiveRoot = Resolve-PackagePath $stageRoot ('runtime-archive\' + $key)
    $archived = 0; $deleted = 0; $skipped = 0
    $failures = New-Object 'System.Collections.Generic.List[string]'
    $cleanupLock = $null
    try {
        if (!(Test-Path -LiteralPath $runtimeRoot -PathType Container) -and
            (!$purge -or !(Test-Path -LiteralPath $archiveRoot -PathType Container))) {
            return [pscustomobject]@{ Archived=0; Deleted=0; Skipped=0; Errors=@(); ArchiveRoot=$archiveRoot }
        }
        [IO.Directory]::CreateDirectory($runtimeRoot) | Out-Null
        $cleanupLock = [IO.File]::Open((Resolve-PackagePath $runtimeRoot 'cleanup.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        $observationRoot = ''
        if ($purge) {
            # 退出证据放在批次之外，保持每个日志批次严格只有三个原文件。
            $observationRoot = Resolve-PackagePath $runtimeRoot '.retention-exits'
            [IO.Directory]::CreateDirectory($observationRoot) | Out-Null
        }
        Import-Module (Join-Path $PSHOME 'Modules\CimCmdlets\CimCmdlets.psd1') -ErrorAction Stop
        $roots = @($runtimeRoot)
        if ($purge -and (Test-Path -LiteralPath $archiveRoot -PathType Container)) { $roots += $archiveRoot }
        foreach ($root in $roots) {
            foreach ($batch in @(Get-ChildItem -LiteralPath $root -Directory -Force)) {
                $handles = New-Object 'System.Collections.Generic.List[IO.FileStream]'
                $observationPath = ''
                try {
                    if ($batch.Name -cnotmatch '^\d{8}-\d{9}-[a-f0-9]{32}$') { $skipped++; continue }
                    $source = Resolve-PackagePath $root $batch.Name
                    if ($purge) { $observationPath = Resolve-PackagePath $observationRoot ((Runtime-EvidenceHash $source.ToUpperInvariant()) + '.json') }
                    $files = @(Get-ChildItem -LiteralPath $source -Force)
                    if ($files.Count -ne 3 -or @($files | Where-Object { $_.PSIsContainer -or $_.Name -cnotin @('process.json','stdout.log','stderr.log') }).Count -gt 0) {
                        if ($purge) { throw '日志批次含未知文件，退出证据已失效。' }
                        $skipped++; continue
                    }
                    $recentFiles = @($files | Where-Object { $_.LastWriteTimeUtc -ge $cutoff }).Count -gt 0
                    if (!$purge -and $recentFiles) { $skipped++; continue }
                    foreach ($file in $files) {
                        $handles.Add([IO.File]::Open((Resolve-PackagePath $source $file.Name), 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
                    }
                    $metadata = Get-Content -LiteralPath (Resolve-PackagePath $source 'process.json') -Raw -Encoding UTF8 | ConvertFrom-Json
                    $processId = [int]$metadata.ProcessId
                    if ($processId -le 0 -or ([string]$metadata.DllPath).Replace('/','\') -ine $dll.Replace('/','\')) {
                        if ($purge) { throw '日志进程身份不明，退出证据已失效。' }
                        $skipped++; continue
                    }
                    $recentOrigin = $false
                    foreach ($value in @([string]$metadata.StartedUtc, [string]$metadata.CreatedUtc)) {
                        if ($value -notmatch '(Z|[+-]\d{2}:\d{2})$') { throw '日志时间缺少时区。' }
                        if ([DateTimeOffset]::Parse($value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime -ge $cutoff) { $recentOrigin = $true }
                    }
                    if (!$purge -and $recentOrigin) { throw '日志时间未过保留期。' }
                    if (@(Get-CimInstance Win32_Process -Filter ('ProcessId=' + $processId) -ErrorAction Stop).Count -gt 0) {
                        if ($purge) { throw '进程仍存在，退出证据已失效。' }
                        $skipped++; continue
                    }
                    if ($purge) {
                        $evidence = $batch.Name + '|' + $processId + '|' + [string]$metadata.CreatedUtc + '|' + [string]$metadata.StartedUtc
                        $evidence += '|' + (Runtime-EvidenceHash ([IO.File]::ReadAllText((Resolve-PackagePath $source 'process.json'), [Text.Encoding]::UTF8)))
                        foreach ($file in @($files | Sort-Object Name)) { $evidence += '|' + $file.Name + '|' + $file.Length + '|' + $file.LastWriteTimeUtc.Ticks }
                        $evidenceHash = Runtime-EvidenceHash $evidence
                        $observation = Read-RuntimeObservation $observationPath
                        $firstAbsent = $null
                        try {
                            if ($null -ne $observation -and $observation.Version -eq 1 -and $observation.State -ceq 'Absent' -and
                                $observation.BatchId -ceq $batch.Name -and [int]$observation.ProcessId -eq $processId -and
                                $observation.CreatedUtc -ceq [string]$metadata.CreatedUtc -and $observation.EvidenceHash -ceq $evidenceHash -and
                                [string]$observation.FirstAbsentUtc -match '(Z|[+-]\d{2}:\d{2})$') {
                                $firstAbsent = [DateTimeOffset]::Parse([string]$observation.FirstAbsentUtc, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
                                if ($firstAbsent -gt [DateTime]::UtcNow) { $firstAbsent = $null }
                            }
                        } catch { $firstAbsent = $null }
                        if ($null -eq $firstAbsent) {
                            $firstAbsent = [DateTime]::UtcNow
                            Write-RuntimeObservation $observationPath @{Version=1;State='Absent';BatchId=$batch.Name;ProcessId=$processId;
                                CreatedUtc=[string]$metadata.CreatedUtc;EvidenceHash=$evidenceHash;FirstAbsentUtc=$firstAbsent.ToString('o')}
                        }
                        # 老日志不等于早已退出；首次确认 PID 消失后仍等待完整 48 小时。
                        if ($firstAbsent -ge $cutoff -or $recentFiles -or $recentOrigin) { $skipped++; continue }
                    }
                    $current = @(Get-ChildItem -LiteralPath $source -Force)
                    if ($current.Count -ne 3 -or @($current | Where-Object { $_.PSIsContainer -or $_.Name -cnotin @('process.json','stdout.log','stderr.log') -or $_.LastWriteTimeUtc -ge $cutoff }).Count -gt 0) { $skipped++; continue }
                    Assert-SafeTree $source
                    foreach ($handle in $handles) { $handle.Dispose() }
                    $handles.Clear()
                    if ([IO.Path]::GetDirectoryName($source) -ine $root) { throw '日志路径越界。' }
                    if ($purge) {
                        # 仅三个已核验文件；不跟随链接，也不删除运行中进程的日志。
                        foreach ($file in @(Get-ChildItem -LiteralPath $source -Force)) { Assert-SafeTree $file.FullName }
                        [IO.Directory]::Delete($source, $true)
                        Write-RuntimeObservation $observationPath @{Version=1;State='Deleted';BatchId=$batch.Name;DeletedUtc=[DateTime]::UtcNow.ToString('o')}
                        $deleted++
                    } else {
                        $destination = Resolve-PackagePath $archiveRoot $batch.Name
                        if (Test-Path -LiteralPath $destination) { $skipped++; continue }
                        [IO.Directory]::CreateDirectory($archiveRoot) | Out-Null
                        [IO.Directory]::Move($source, $destination)
                        $archived++
                    }
                } catch {
                    $skipped++; $failures.Add($batch.Name + '：' + $_.Exception.Message)
                    if ($purge -and $observationPath.Length -gt 0) {
                        try { Write-RuntimeObservation $observationPath @{Version=1;State='Unconfirmed';BatchId=$batch.Name;UpdatedUtc=[DateTime]::UtcNow.ToString('o')} }
                        catch { $failures.Add('无法重置退出证据：' + $_.Exception.Message) }
                    }
                }
                finally { foreach ($handle in $handles) { $handle.Dispose() } }
            }
        }
    } finally { if ($null -ne $cleanupLock) { $cleanupLock.Dispose() } }
    return [pscustomobject]@{ Archived=$archived; Deleted=$deleted; Skipped=$skipped; Errors=@($failures.ToArray()); ArchiveRoot=$archiveRoot }
}

""";

    internal const string Script = CleanupFunctions + """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version 2
$runDirectory = $PSScriptRoot
$cleanupStatus = Join-Path $runDirectory 'cleanup-status.json'
$cleanupLock = $null
$archived = 0
$skipped = 0
$failures = New-Object 'System.Collections.Generic.List[string]'
$archiveRoot = ''
$cutoff = [DateTime]::UtcNow.AddHours(-72)

function Save-CleanupState([string]$state, [string]$message) {
    Assert-SafeTree $cleanupStatus
    $value = @{ State = $state; Message = $message; Archived = $script:archived; Skipped = $script:skipped;
        Errors = @($script:failures.ToArray()); ArchiveRoot = $script:archiveRoot;
        CutoffUtc = $script:cutoff.ToString('o'); UpdatedUtc = [DateTime]::UtcNow.ToString('o'); WorkerPid = $PID }
    [IO.File]::WriteAllText($cleanupStatus, (ConvertTo-Json $value -Depth 5), [Text.UTF8Encoding]::new($false))
}

function Read-LogTimestamp([string]$value) {
    # 不接受缺失时区的历史记录；无法确认的批次保留原处。
    if ($value -notmatch '(Z|[+-]\d{2}:\d{2})$') { throw '日志进程时间缺少时区。' }
    return [DateTimeOffset]::Parse($value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
}

try {
    Assert-SafeTree $runDirectory
    $requestPath = Resolve-PackagePath $runDirectory 'request.json'
    $publishStatus = Resolve-PackagePath $runDirectory 'status.json'
    $request = Get-Content -LiteralPath $requestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $published = Get-Content -LiteralPath $publishStatus -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$request.Backend -or $published.State -ne 'Succeeded') { throw '仅在后端重启或更新成功后归档日志。' }
    $target = [IO.Path]::GetFullPath([string]$request.RemoteDirectory).TrimEnd('\')
    Assert-SafeTree $target
    if ($target -eq [IO.Path]::GetPathRoot($target).TrimEnd('\')) { throw '目标不能是磁盘根目录。' }
    $stageRoot = [IO.Path]::GetDirectoryName($runDirectory)
    $expectedStage = [IO.Path]::Combine([IO.Path]::GetDirectoryName($target), '.' + [IO.Path]::GetFileName($target) + '.ads-publish')
    if ($stageRoot -ne $expectedStage) { throw '清理任务目录与服务目录不匹配。' }
    $dll = ([string]$request.DllPath).Replace('/','\')
    Resolve-PackagePath $target $dll | Out-Null
    if (!$dll.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)) { throw '日志目标必须是 DLL。' }
    Save-CleanupState 'Running' '正在检查旧日志；归档可恢复，不释放磁盘空间。'
    $summary = Invoke-RuntimeCleanup $stageRoot $dll $cutoff $false
    $archiveRoot = $summary.ArchiveRoot
    $archived = $summary.Archived
    $skipped = $summary.Skipped
    foreach ($errorText in $summary.Errors) { $failures.Add($errorText) }
    $state = if ($failures.Count -gt 0) { 'CompletedWithWarnings' } else { 'Succeeded' }
    Save-CleanupState $state ('已归档 ' + $archived + ' 个批次，保留 ' + $skipped + ' 个批次。恢复时可将归档批次移回对应 runtime 目录，禁止覆盖同名目录。')
} catch {
    $failures.Add($_.Exception.Message)
    try { Save-CleanupState 'Failed' $_.Exception.Message }
    catch { [Console]::Error.WriteLine('无法保存日志清理结果：' + $_.Exception.Message) }
} finally { if ($null -ne $cleanupLock) { $cleanupLock.Dispose() } }

""";
}
