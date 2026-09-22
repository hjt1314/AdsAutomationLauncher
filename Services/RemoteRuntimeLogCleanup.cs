namespace AdsAutomationLauncher.Services;

/// <summary>重启、更新成功后独立归档服务器旧日志；不永久删除，不影响发布结果。</summary>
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

    internal const string Script = """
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
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($dll.ToUpperInvariant()))).Replace('-','') }
    finally { $algorithm.Dispose() }
    $runtimeRoot = Resolve-PackagePath $stageRoot ('runtime\' + $key)
    $archiveRoot = Resolve-PackagePath $stageRoot ('runtime-archive\' + $key)
    Save-CleanupState 'Running' '正在检查旧日志；归档可恢复，不释放磁盘空间。'
    if (!(Test-Path -LiteralPath $runtimeRoot -PathType Container)) {
        Save-CleanupState 'Succeeded' '没有可归档的运行日志。'
        return
    }
    $lockPath = Resolve-PackagePath $runtimeRoot 'cleanup.lock'
    try { $cleanupLock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None') }
    catch {
        Save-CleanupState 'Skipped' ('未取得清理锁，本次保留日志：' + $_.Exception.Message)
        return
    }
    Import-Module (Join-Path $PSHOME 'Modules\CimCmdlets\CimCmdlets.psd1') -ErrorAction Stop
    foreach ($batch in @(Get-ChildItem -LiteralPath $runtimeRoot -Directory -Force)) {
        $handles = New-Object 'System.Collections.Generic.List[System.IO.FileStream]'
        try {
            if ($batch.Name -cnotmatch '^\d{8}-\d{9}-[a-f0-9]{32}$') { $skipped++; continue }
            $source = Resolve-PackagePath $runtimeRoot $batch.Name
            $destination = Resolve-PackagePath $archiveRoot $batch.Name
            $files = @(Get-ChildItem -LiteralPath $source -Force)
            # 仅移动启动器生成的完整批次，未知文件或子目录不递归处理。
            if ($files.Count -ne 3 -or @($files | Where-Object { $_.PSIsContainer -or $_.Name -cnotin @('process.json','stdout.log','stderr.log') }).Count -gt 0) {
                $skipped++; continue
            }
            if (@($files | Where-Object { $_.LastWriteTimeUtc -ge $cutoff }).Count -gt 0) { $skipped++; continue }
            foreach ($file in $files) {
                $filePath = Resolve-PackagePath $source $file.Name
                # 检查期间拒绝仍被写入的文件，即使进程记录过期也不移动。
                $handles.Add([IO.File]::Open($filePath, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
            }
            $metadataPath = Resolve-PackagePath $source 'process.json'
            $metadata = Get-Content -LiteralPath $metadataPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $processId = [int]$metadata.ProcessId
            if ($processId -le 0 -or ([string]$metadata.DllPath).Replace('/','\') -ine $dll) { $skipped++; continue }
            $started = Read-LogTimestamp ([string]$metadata.StartedUtc)
            $created = Read-LogTimestamp ([string]$metadata.CreatedUtc)
            if ($started -ge $cutoff -or $created -ge $cutoff) { $skipped++; continue }
            # PID 即使已复用也保守跳过；查询失败进入该批次错误记录，不能被当作已退出。
            $running = @(Get-CimInstance Win32_Process -Filter ('ProcessId=' + $processId) -ErrorAction Stop)
            if ($running.Count -gt 0) { $skipped++; continue }
            $currentFiles = @(Get-ChildItem -LiteralPath $source -Force)
            if ($currentFiles.Count -ne 3 -or @($currentFiles | Where-Object {
                $_.PSIsContainer -or $_.Name -cnotin @('process.json','stdout.log','stderr.log') -or $_.LastWriteTimeUtc -ge $cutoff
            }).Count -gt 0) { $skipped++; continue }
            Assert-SafeTree $source
            Assert-SafeTree $destination
            if (Test-Path -LiteralPath $destination) { $skipped++; continue }
            [IO.Directory]::CreateDirectory($archiveRoot) | Out-Null
            # 源、目标均由已校验的服务根目录与批次名构成；同卷原子移动，不覆盖已存归档。
            # Windows 移动父目录前必须关闭子文件句柄；已确认旧进程退出，新启动使用独立批次。
            foreach ($handle in $handles) { $handle.Dispose() }
            $handles.Clear()
            [IO.Directory]::Move($source, $destination)
            $archived++
        } catch {
            $skipped++
            $failures.Add($batch.Name + '：' + $_.Exception.Message)
        } finally { foreach ($handle in $handles) { $handle.Dispose() } }
    }
    $state = if ($failures.Count -gt 0) { 'CompletedWithWarnings' } else { 'Succeeded' }
    Save-CleanupState $state ('已归档 ' + $archived + ' 个批次，保留 ' + $skipped + ' 个批次。恢复时可将归档批次移回对应 runtime 目录，禁止覆盖同名目录。')
} catch {
    $failures.Add($_.Exception.Message)
    try { Save-CleanupState 'Failed' $_.Exception.Message }
    catch { [Console]::Error.WriteLine('无法保存日志清理结果：' + $_.Exception.Message) }
} finally { if ($null -ne $cleanupLock) { $cleanupLock.Dispose() } }

""";
}
