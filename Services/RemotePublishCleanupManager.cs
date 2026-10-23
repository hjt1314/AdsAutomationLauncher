using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

internal sealed class PublishCleanupBatch
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public string UpdatedUtc { get; set; } = "";
    public string State { get; set; } = "";
    public long Bytes { get; set; } = -1;
    public string Reason { get; set; } = "";
    public string Token { get; set; } = "";
    public bool Eligible { get; set; }
}

internal sealed class PublishCleanupResult
{
    public string ArchiveRoot { get; set; } = "";
    public List<PublishCleanupBatch> Batches { get; set; } = new();
    public List<string> Results { get; set; } = new();
}

internal sealed record CompletedReleaseRetention(string ReleaseId, DateTimeOffset FinishedUtc);

/// <summary>桌面默认同卷归档；仅 Agent 显式入口按 48 小时策略删除重数据，保留执行回执。</summary>
internal static class RemotePublishCleanupManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    internal static PublishCleanupResult Scan(RemotePublishSettings settings) => Execute(settings, []);

    /// <summary>仅回收明确结束的 Agent 数据；带发布租约的批次须同时提供已完成的 release 身份。</summary>
    internal static PublishCleanupResult PurgeExpiredForAgent(RemotePublishSettings settings,
        IReadOnlyList<CompletedReleaseRetention>? completedReleases = null)
    {
        var completed = completedReleases ?? [];
        if (completed.Count > 1000 || completed.Any(item => !Guid.TryParse(item.ReleaseId, out _) ||
            item.FinishedUtc == default || item.FinishedUtc > DateTimeOffset.UtcNow) ||
            completed.Select(item => item.ReleaseId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != completed.Count)
            throw new ArgumentException("已完成发布的身份或时间无效。", nameof(completedReleases));
        return Execute(settings, [], agentPurge: true, completed);
    }

    internal static PublishCleanupResult Archive(RemotePublishSettings settings, IReadOnlyList<PublishCleanupBatch> selected)
    {
        if (selected.Count == 0 || selected.Count > 100 || selected.Any(batch => !batch.Eligible ||
            !Regex.IsMatch(batch.Id, @"^\d{8}-\d{6}-[a-f0-9]{12}$") || !Regex.IsMatch(batch.Token, "^[A-F0-9]{64}$")) ||
            selected.Select(batch => batch.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Count)
            throw new InvalidOperationException("请重新扫描并选择 1–100 个可归档批次。");
        return Execute(settings, selected);
    }

    private static PublishCleanupResult Execute(RemotePublishSettings settings, IReadOnlyList<PublishCleanupBatch> selected,
        bool agentPurge = false, IReadOnlyList<CompletedReleaseRetention>? completed = null)
    {
        var snapshot = settings.Copy();
        var errors = RemotePublishManager.Validate(new ServiceConfig { Publish = snapshot }, forPublish: false);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        if (string.IsNullOrWhiteSpace(snapshot.HostKeyFingerprint))
            throw new InvalidOperationException("请先测试连接、确认服务器指纹并保存服务。");
        if (!Regex.IsMatch(snapshot.RemoteDirectory, @"^[A-Za-z]:[\\/]") ||
            !RemotePublishManager.IsSafeRelativePath(snapshot.RemoteDirectory[3..].TrimEnd('\\', '/')))
            throw new InvalidOperationException("服务器目标必须是具体的 Windows 本地磁盘目录。");
        var input = JsonSerializer.Serialize(new
        {
            Target = Path.GetFullPath(snapshot.RemoteDirectory).TrimEnd('\\', '/'),
            Selected = selected.Select(batch => new { batch.Id, batch.Token }).ToArray(),
            Mode = agentPurge ? "AgentPurge48Hours" : "Archive72Hours", DllPath = snapshot.DllPath,
            CompletedReleases = completed ?? []
        });
        var script = "$inputJson = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(input)) + "'))\n" +
            (agentPurge ? RemoteRuntimeLogCleanup.CleanupFunctions : "") + Script;
        using var connection = new RemotePublishManager.RemoteConnection(snapshot, _ => false);
        connection.Ssh.Connect();
        using var command = connection.Ssh.CreateCommand(agentPurge ? AgentInputCommand : BuildCommand(script));
        command.CommandTimeout = TimeSpan.FromMinutes(5);
        try
        {
            string output;
            if (agentPurge)
            {
                // 完整脚本走标准输入，避免 SSH 的 Windows shell 命令行长度限制。
                var execution = command.ExecuteAsync(CancellationToken.None);
                try
                {
                    using (var stream = command.CreateInputStream())
                    {
                        var bytes = BuildInputScriptBytes(script);
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
                catch
                {
                    _ = execution.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw;
                }
                execution.GetAwaiter().GetResult();
                output = command.Result;
            }
            else output = command.Execute();
            if (command.ExitStatus != 0)
                throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? "服务器未返回成功状态。" : command.Error.Trim());
            return JsonSerializer.Deserialize<PublishCleanupResult>(output.TrimStart('\uFEFF'), JsonOptions)
                ?? throw new IOException("服务器未返回有效清理结果。");
        }
        catch (Exception ex) when (selected.Count > 0 || agentPurge)
        {
            // 断线可能发生在移动之后；不能自动重发或把客户端异常解释为未执行。
            throw new IOException("清理结果待核查；请重新扫描保留的回执，不要依据连接异常判断文件未处理。" + ex.Message, ex);
        }
    }

    internal const string AgentInputCommand = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -Command -";

    internal static byte[] BuildInputScriptBytes(string script)
    {
        var content = Encoding.UTF8.GetBytes(script);
        if (content.Length > 4 * 1024 * 1024) throw new InvalidOperationException("清理请求超过安全输入上限。");
        var bootstrap = "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';" +
            "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);try{& ([ScriptBlock]::Create(" +
            "[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + Convert.ToBase64String(content) +
            "'))))}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1};exit 0\r\n";
        return Encoding.ASCII.GetBytes(bootstrap);
    }

    internal static string BuildCommand(string script)
    {
        // 压缩脚本避免超过 Windows 命令行上限；请求参数只通过 Base64 JSON 传入。
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(script));
        var bootstrap = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
            "[Console]::OutputEncoding=[Text.Encoding]::UTF8; try { " +
            "$m=[IO.MemoryStream]::new([Convert]::FromBase64String('" + Convert.ToBase64String(buffer.ToArray()) + "')); " +
            "$z=[IO.Compression.GZipStream]::new($m,[IO.Compression.CompressionMode]::Decompress); " +
            "$r=[IO.StreamReader]::new($z,[Text.Encoding]::UTF8); " +
            "try { & ([ScriptBlock]::Create($r.ReadToEnd())) } finally { $r.Dispose(); $z.Dispose(); $m.Dispose() } " +
            "} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        var command = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap));
        if (command.Length > 30000) throw new InvalidOperationException("本次选择过多，请减少批次后重试。");
        return command;
    }

    // 在发布器的业务异常处理结束后追加；清理失败只留下独立回执，不改变发布状态。
    internal const string PayloadCleanupScript = """
if ($deploymentSucceeded -and !$restartOnly -and $request.PSObject.Properties.Name -contains 'AgentRetention' -and $request.AgentRetention) {
    $payloadCleanupLock = $null
    $payloadHandles = New-Object 'System.Collections.Generic.List[IO.FileStream]'
    $payloadMarker = Join-Path $runDirectory 'payload-cleanup.json'
    try {
        Assert-SafeTree $runDirectory
        Assert-SafeTree $payloadMarker
        if ([IO.Path]::GetDirectoryName($runDirectory) -ine $stageRoot) { throw '解压目录所属批次不匹配。' }
        if (@($request.Files | Where-Object { ([string]$_.Path).EndsWith('.sql', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0) { throw '保留 SQL 执行可能引用的解压文件。' }
        $payloadCleanupLock = [IO.File]::Open((Join-Path $stageRoot 'deploy.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
        $published = Get-Content -LiteralPath (Join-Path $runDirectory 'status.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($published.State -cne 'Succeeded') { throw '发布结果尚未确认。' }
        $payloadPath = Resolve-PackagePath $runDirectory 'payload'
        $queue = New-Object 'System.Collections.Generic.Queue[string]'
        $queue.Enqueue($payloadPath)
        $actual = @{}
        $allowedDirectories = @{}
        foreach ($file in @($request.Files)) {
            for ($parent = [IO.Path]::GetDirectoryName(([string]$file.Path).Replace('/','\')); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
                $allowedDirectories[$parent.Replace('\','/')] = $true
            }
        }
        $entryCount = 0
        while ($queue.Count -gt 0) {
            $directory = $queue.Dequeue(); Assert-SafeTree $directory
            foreach ($entry in @(Get-ChildItem -LiteralPath $directory -Force)) {
                Assert-SafeTree $entry.FullName
                $entryCount++
                if ($entryCount -gt 100000) { throw '解压目录条目数量异常。' }
                $relative = $entry.FullName.Substring($payloadPath.Length + 1).Replace('\','/')
                if ($entry.PSIsContainer) {
                    if (!$allowedDirectories.ContainsKey($relative)) { throw '解压目录含未知子目录。' }
                    $queue.Enqueue($entry.FullName)
                }
                else {
                    if ($actual.Count -ge 100000) { throw '解压文件数量异常。' }
                    $actual[$relative] = $entry.FullName
                    $payloadHandles.Add([IO.File]::Open($entry.FullName, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
                }
            }
        }
        if ($actual.Count -ne @($request.Files).Count) { throw '解压文件清单数量已变化。' }
        foreach ($file in @($request.Files)) {
            $name = ([string]$file.Path).Replace('\','/')
            if (!$actual.ContainsKey($name) -or (Get-Sha256 $actual[$name]) -cne [string]$file.Hash) { throw '解压文件与已发布清单不匹配。' }
        }
        $marker = @{Version=1;State='Removing';PackageHash=[string]$request.ExpectedPackageHash;FinishedUtc=[DateTime]::UtcNow.ToString('o')}
        [IO.File]::WriteAllText($payloadMarker, (ConvertTo-Json $marker), [Text.UTF8Encoding]::new($false))
        foreach ($handle in $payloadHandles) { $handle.Dispose() }
        $payloadHandles.Clear()
        Assert-SafeTree $payloadPath
        if ([IO.Path]::GetDirectoryName($payloadPath) -ine $runDirectory) { throw '解压目录越界。' }
        [IO.Directory]::Delete($payloadPath, $true)
        $marker.State = 'Deleted'
        [IO.File]::WriteAllText($payloadMarker, (ConvertTo-Json $marker), [Text.UTF8Encoding]::new($false))
    } catch {
        [Console]::Error.WriteLine('发布已成功，解压目录清理未完成：' + $_.Exception.Message)
    } finally {
        foreach ($handle in $payloadHandles) { $handle.Dispose() }
        if ($null -ne $payloadCleanupLock) { $payloadCleanupLock.Dispose() }
    }
}

""";

    internal const string Script = """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version 2
$inputData = $inputJson | ConvertFrom-Json
$agentPurge = $inputData.PSObject.Properties.Name -contains 'Mode' -and $inputData.Mode -ceq 'AgentPurge48Hours'
$cutoff = [DateTime]::UtcNow.AddHours($(if ($agentPurge) { -48 } else { -72 }))
$completedReleases = @{}
$lock = $null

function Assert-Path([string]$path) {
    if ($path -notmatch '^[A-Za-z]:[\\/]') { throw '只支持 Windows 本地绝对路径。' }
    $cursor = [IO.Path]::GetFullPath($path)
    foreach ($part in $cursor.Substring(3).Split('\')) {
        if (!$part -or $part -in @('.','..') -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
            $part -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') { throw '非法路径。' }
    }
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if (((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ('拒绝符号链接或联接点：' + $cursor)
            }
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
}
function Read-Json([string]$path) {
    Assert-Path $path
    $file = Get-Item -LiteralPath $path -Force
    if ($file.PSIsContainer -or $file.Length -gt 16777216) { throw '元数据无效或过大。' }
    return (Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
}
function Timestamp([string]$value) {
    if ($value -notmatch '(Z|[+-]\d{2}:\d{2})$') { throw '状态时间缺少时区。' }
    return [DateTimeOffset]::Parse($value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
}
function Assert-SafeTree([string]$path) { Assert-Path $path }
function Resolve-PackagePath([string]$root, [string]$relative) {
    $full = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $relative))
    if (!$full.StartsWith([IO.Path]::GetFullPath($root).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '路径越界。' }
    Assert-Path $full
    return $full
}
function Assert-CompletedRelease([string]$releaseId) {
    if (!$completedReleases.ContainsKey($releaseId) -or $completedReleases[$releaseId] -ge $cutoff) { throw '发布批次未确认结束满 48 小时。' }
    if (Test-Path -LiteralPath (Join-Path $stage 'release.lock')) { throw '存在活动发布租约，保留恢复依赖。' }
}
function Hash-Text([string]$value) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($value))).Replace('-','') }
    finally { $algorithm.Dispose() }
}
function Tree-Files([string]$root) {
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($root)
    $count = 0
    while ($queue.Count -gt 0) {
        $directory = $queue.Dequeue()
        Assert-Path $directory
        foreach ($entry in @(Get-ChildItem -LiteralPath $directory -Force)) {
            Assert-Path $entry.FullName
            $count++
            if ($count -gt 100000) { throw '批次超过 100000 项，请人工核查。' }
            if ($entry.PSIsContainer) { $queue.Enqueue($entry.FullName) }
            else { $entry }
        }
    }
}
function Inspect-Batch([IO.DirectoryInfo]$directory) {
    $row = [pscustomobject]@{ Id=$directory.Name; Path=$directory.FullName; UpdatedUtc=''; State='Unknown';
        Bytes=[long]-1; Reason=''; Token=''; Eligible=$false; Publication=$false }
    try {
        Assert-Path $row.Path
        $request = Read-Json (Join-Path $row.Path 'request.json')
        $state = Read-Json (Join-Path $row.Path 'status.json')
        if ([IO.Path]::GetFullPath([string]$request.RemoteDirectory).TrimEnd('\') -ine $target) { throw '请求目标不匹配。' }
        $row.State = [string]$state.State
        $updated = Timestamp ([string]$state.UpdatedUtc)
        $row.UpdatedUtc = $updated.ToString('o')
        if ($row.State -ne 'Succeeded') {
            if (!$agentPurge -or $row.State -ne 'Failed' -or
                $state.PSObject.Properties.Name -notcontains 'RecoveryState' -or $state.RecoveryState -notin @('Completed','NotNeeded') -or
                $state.PSObject.Properties.Name -notcontains 'FinishedUtc') { throw '失败恢复未确认、进行中或结果待确认，保留原处。' }
        }
        if ($agentPurge) {
            if ($state.PSObject.Properties.Name -contains 'FinishedUtc' -and ![string]::IsNullOrWhiteSpace([string]$state.FinishedUtc)) {
                $updated = Timestamp ([string]$state.FinishedUtc)
                $row.UpdatedUtc = $updated.ToString('o')
            }
            if ($request.PSObject.Properties.Name -contains 'ReleaseId' -and ![string]::IsNullOrWhiteSpace([string]$request.ReleaseId)) { Assert-CompletedRelease ([string]$request.ReleaseId) }
        }
        $restart = ($request.PSObject.Properties.Name -contains 'RestartOnly' -and [bool]$request.RestartOnly) -or
            ($request.PSObject.Properties.Name -contains 'StopOnly' -and [bool]$request.StopOnly)
        $row.Publication = !$restart
        if ($updated -ge $cutoff) { throw '尚未超过保留期，保留原处。' }
        if ([int]$state.WorkerPid -le 0 -or @(Get-Process -ErrorAction Stop | Where-Object { $_.Id -eq [int]$state.WorkerPid }).Count -gt 0) {
            throw '发布工作进程仍存在或身份无效，保留原处。'
        }
        # SQL 执行可能仍引用上传的 payload，保守保护含 SQL 的发布批次。
        if (@($request.Files | Where-Object { ([string]$_.Path).EndsWith('.sql', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0) {
            throw '包含 SQL 文件，保留执行依赖与审计记录。'
        }
        $cleanupScript = Join-Path $row.Path 'cleanup-runtime-logs.ps1'
        $cleanupStatus = Join-Path $row.Path 'cleanup-status.json'
        if ((Test-Path -LiteralPath $cleanupScript) -or (Test-Path -LiteralPath $cleanupStatus)) {
            $cleanup = Read-Json $cleanupStatus
            if ($cleanup.State -notin @('Succeeded','Skipped','CompletedWithWarnings') -or
                (Timestamp ([string]$cleanup.UpdatedUtc)) -ge $cutoff) { throw '日志归档子任务未安全结束或近期仍有活动。' }
            if ([int]$cleanup.WorkerPid -le 0 -or @(Get-Process -ErrorAction Stop | Where-Object { $_.Id -eq [int]$cleanup.WorkerPid }).Count -gt 0) {
                throw '日志归档工作进程仍存在或身份无效。'
            }
        }
        $allowedFiles = @('request.json','status.json','deploy.ps1','package.zip','backup-manifest.json','cleanup-runtime-logs.ps1','cleanup-status.json','payload-cleanup.json','retention-purged.json')
        foreach ($entry in @(Get-ChildItem -LiteralPath $row.Path -Force)) {
            if (($entry.PSIsContainer -and $entry.Name -notin @('payload','backup') -and !($agentPurge -and $entry.Name -eq 'failed-files')) -or
                (!$entry.PSIsContainer -and $entry.Name -notin $allowedFiles)) { throw '含未知文件或失败恢复目录，保留原处。' }
        }
        if (!$restart) {
            $purged = Test-Path -LiteralPath (Join-Path $row.Path 'retention-purged.json') -PathType Leaf
            if ($purged) {
                $marker = Read-Json (Join-Path $row.Path 'retention-purged.json')
                if ($marker.Version -ne 1 -or $marker.Kind -ne 'Publish' -or $marker.State -notin @('Removing','Completed') -or
                    $marker.RequestHash -cne (Hash-Text (Get-Content -LiteralPath (Join-Path $row.Path 'request.json') -Raw -Encoding UTF8))) { throw '清理回执无效。' }
            }
            if ($row.State -eq 'Succeeded' -and !$purged) {
                if (!(Test-Path -LiteralPath (Join-Path $row.Path 'package.zip') -PathType Leaf)) { throw '发布包缺失。' }
                if (!(Test-Path -LiteralPath (Join-Path $row.Path 'payload') -PathType Container)) {
                    $marker = Read-Json (Join-Path $row.Path 'payload-cleanup.json')
                    if ($marker.Version -ne 1 -or $marker.State -notin @('Removing','Deleted') -or
                        $marker.PackageHash -cne $request.ExpectedPackageHash) { throw '解压目录缺失且无有效清理回执。' }
                }
                $null = Read-Json (Join-Path $row.Path 'backup-manifest.json')
            }
        }
        $files = @(Tree-Files $row.Path | Sort-Object FullName)
        $fingerprint = New-Object Text.StringBuilder
        $size = [long]0
        foreach ($file in $files) {
            if ($file.LastWriteTimeUtc -ge $cutoff) { throw '批次文件近期仍有写入，保留原处。' }
            $size += $file.Length
            [void]$fingerprint.AppendLine($file.FullName + '|' + $file.Length + '|' + $file.LastWriteTimeUtc.Ticks)
        }
        $row.Bytes = $size
        [void]$fingerprint.AppendLine((Get-Content -LiteralPath (Join-Path $row.Path 'request.json') -Raw -Encoding UTF8))
        [void]$fingerprint.AppendLine((Get-Content -LiteralPath (Join-Path $row.Path 'status.json') -Raw -Encoding UTF8))
        $row.Token = Hash-Text $fingerprint.ToString()
        $row.Eligible = $true
        $row.Reason = if ($agentPurge) { '可清理超过 48 小时的重数据，保留回执' } else { '可归档（同盘，不释放空间）' }
    } catch { $row.Reason = $_.Exception.Message }
    return $row
}
function Scan-Batches {
    $scanRoots = @($stage)
    if ($agentPurge -and (Test-Path -LiteralPath $archive -PathType Container)) { $scanRoots += $archive }
    $rows = @(foreach ($scanRoot in $scanRoots) { foreach ($directory in @(Get-ChildItem -LiteralPath $scanRoot -Directory -Force)) {
        # runtime、runtime-archive、history-archive 及未知目录从不递归扫描或移动。
        if ($directory.Name -cmatch '^\d{8}-\d{6}-[a-f0-9]{12}$') { Inspect-Batch $directory }
    } })
    $latestIds = @($rows | Where-Object { $_.State -eq 'Succeeded' -and $_.Publication } |
        Sort-Object UpdatedUtc -Descending | Select-Object -First 2 -ExpandProperty Id)
    foreach ($row in $rows) {
        if (!$agentPurge -and $latestIds -contains $row.Id) { $row.Eligible=$false; $row.Reason='保留最近两次成功发布，用于恢复。' }
    }
    return $rows
}

function Write-PurgeMarker([string]$path, $value) {
    Assert-Path $path
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $value -Depth 6))
    $stream = [IO.File]::Open($path, 'Create', 'Write', 'None')
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Remove-HeavyDirectory([string]$parent, [string]$name) {
    if ($name -notin @('payload','backup','failed-files','files')) { throw '不允许清理该目录。' }
    $path = Resolve-PackagePath $parent $name
    if (!(Test-Path -LiteralPath $path -PathType Container)) { return }
    if ([IO.Path]::GetDirectoryName($path) -ine $parent) { throw '删除路径越界。' }
    $null = @(Tree-Files $path)
    Assert-Path $path
    [IO.Directory]::Delete($path, $true)
}
function Purge-PublishBatch($row) {
    $handles = New-Object 'System.Collections.Generic.List[IO.FileStream]'
    try {
        $parent = [IO.Path]::GetDirectoryName($row.Path)
        if ($parent -ine $stage -and $parent -ine $archive) { throw '清理批次越界。' }
        foreach ($file in @(Tree-Files $row.Path)) {
            $handles.Add([IO.File]::Open($file.FullName, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
        }
        $fresh = Inspect-Batch (Get-Item -LiteralPath $row.Path -Force)
        if (!$fresh.Eligible -or $fresh.Token -cne $row.Token) { throw '批次或文件已变化。' }
        foreach ($handle in $handles) { $handle.Dispose() }
        $handles.Clear()
        $markerPath = Resolve-PackagePath $row.Path 'retention-purged.json'
        $marker = @{ Version=1; Kind='Publish'; State='Removing'; FinishedUtc=[DateTime]::UtcNow.ToString('o');
            RequestHash=(Hash-Text (Get-Content -LiteralPath (Join-Path $row.Path 'request.json') -Raw -Encoding UTF8)) }
        Write-PurgeMarker $markerPath $marker
        foreach ($name in @('payload','backup','failed-files')) { Remove-HeavyDirectory $row.Path $name }
        $package = Resolve-PackagePath $row.Path 'package.zip'
        if ([IO.File]::Exists($package)) { [IO.File]::Delete($package) }
        $marker.State = 'Completed'
        Write-PurgeMarker $markerPath $marker
        $results.Add('已清理发布重数据，保留回执：' + $row.Path)
    } catch { $results.Add('未清理发布批次：' + $row.Path + '；' + $_.Exception.Message) }
    finally { foreach ($handle in $handles) { $handle.Dispose() } }
}
function Purge-ReleaseBackup([IO.DirectoryInfo]$directory) {
    $handles = New-Object 'System.Collections.Generic.List[IO.FileStream]'
    try {
        if ($directory.Name -cnotmatch '^release-backup-([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})-[a-f0-9]{32}$') { return }
        $releaseId = $Matches[1]
        Assert-CompletedRelease $releaseId
        if ([IO.Path]::GetDirectoryName($directory.FullName) -ine $stage) { throw '备份目录越界。' }
        Assert-Path $directory.FullName
        $manifestPath = Join-Path $directory.FullName 'release-backup-manifest.json'
        $manifest = Read-Json $manifestPath
        if ([string]$manifest.ReleaseId -ine $releaseId) { throw '备份清单的发布身份不匹配。' }
        $manifestHash = Hash-Text (Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8)
        $markerPath = Join-Path $directory.FullName 'retention-purged.json'
        $resuming = $false
        if (Test-Path -LiteralPath $markerPath -PathType Leaf) {
            $marker = Read-Json $markerPath
            if ($marker.Version -ne 1 -or $marker.Kind -ne 'ReleaseBackup' -or $marker.ReleaseId -ine $releaseId -or
                $marker.ManifestHash -cne $manifestHash -or $marker.State -notin @('Removing','Completed')) { throw '备份清理回执无效。' }
            $resuming = $marker.State -eq 'Removing'
        }
        foreach ($entry in @(Get-ChildItem -LiteralPath $directory.FullName -Force)) {
            if (($entry.PSIsContainer -and $entry.Name -cne 'files') -or
                (!$entry.PSIsContainer -and $entry.Name -cnotin @('release-backup-manifest.json','retention-purged.json'))) { throw '备份含未知内容。' }
        }
        $filesRoot = Resolve-PackagePath $directory.FullName 'files'
        if (!(Test-Path -LiteralPath $filesRoot -PathType Container)) { return }
        $payloadFiles = @(Tree-Files $filesRoot)
        if ((!$resuming -and $payloadFiles.Count -ne @($manifest.Files).Count) -or $payloadFiles.Count -gt @($manifest.Files).Count) { throw '备份文件数量不匹配。' }
        $seen = @{}
        foreach ($file in @($manifest.Files)) {
            $path = Resolve-PackagePath $filesRoot ([string]$file.Path)
            $exists = Test-Path -LiteralPath $path -PathType Leaf
            if ($seen.ContainsKey($path) -or (!$exists -and !$resuming) -or
                ($exists -and (Get-Item -LiteralPath $path -Force).Length -ne [long]$file.Length)) { throw '备份文件清单不匹配。' }
            $seen[$path] = $true
        }
        foreach ($file in $payloadFiles) { if (!$seen.ContainsKey($file.FullName)) { throw '备份含清单外文件。' } }
        foreach ($file in @(Tree-Files $directory.FullName)) {
            if ($file.LastWriteTimeUtc -ge $cutoff) { throw '备份仍在保留期内。' }
            $handles.Add([IO.File]::Open($file.FullName, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
        }
        Assert-CompletedRelease $releaseId
        foreach ($handle in $handles) { $handle.Dispose() }
        $handles.Clear()
        $marker = @{Version=1;Kind='ReleaseBackup';State='Removing';ReleaseId=$releaseId;ManifestHash=$manifestHash;FinishedUtc=[DateTime]::UtcNow.ToString('o')}
        Write-PurgeMarker $markerPath $marker
        Remove-HeavyDirectory $directory.FullName 'files'
        $marker.State = 'Completed'
        Write-PurgeMarker $markerPath $marker
        $results.Add('已清理程序备份，保留清单：' + $directory.FullName)
    } catch { $results.Add('未清理程序备份：' + $directory.FullName + '；' + $_.Exception.Message) }
    finally { foreach ($handle in $handles) { $handle.Dispose() } }
}

$target = [IO.Path]::GetFullPath([string]$inputData.Target).TrimEnd('\')
Assert-Path $target
if ($target -eq [IO.Path]::GetPathRoot($target).TrimEnd('\')) { throw '目标不能是磁盘根目录。' }
$stage = Join-Path ([IO.Path]::GetDirectoryName($target)) ('.' + [IO.Path]::GetFileName($target) + '.ads-publish')
$archive = Join-Path $stage 'history-archive'
Assert-Path $stage
Assert-Path $archive
$results = New-Object 'System.Collections.Generic.List[string]'
if ($agentPurge) {
    foreach ($item in @($inputData.CompletedReleases)) {
        $id = [string]$item.ReleaseId
        if ($id -notmatch '^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$' -or $completedReleases.ContainsKey($id)) { throw '发布完成记录无效。' }
        $completedReleases[$id] = Timestamp ([string]$item.FinishedUtc)
    }
}
try {
    if (!(Test-Path -LiteralPath $stage -PathType Container)) {
        if (@($inputData.Selected).Count -gt 0) { throw '发布目录不存在，请重新扫描。' }
        @{ ArchiveRoot=$archive; Batches=@(); Results=@() } | ConvertTo-Json -Depth 8 -Compress
        return
    }
    # 使用发布同一把锁，防止扫描/移动与其它客户端的正式更新并发。
    $lockPath = Join-Path $stage 'deploy.lock'
    Assert-Path $lockPath
    $lock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
    $rows = @(Scan-Batches)
    if ($agentPurge) {
        if (Test-Path -LiteralPath (Join-Path $stage 'release.lock')) { throw '目标存在活动发布租约，未清理。' }
        foreach ($row in $rows) {
            if ($row.Eligible) { Purge-PublishBatch $row }
            else { $results.Add('已保留：' + $row.Path + '；' + $row.Reason) }
        }
        foreach ($directory in @(Get-ChildItem -LiteralPath $stage -Directory -Force)) { Purge-ReleaseBackup $directory }
        if (![string]::IsNullOrWhiteSpace([string]$inputData.DllPath) -and ([string]$inputData.DllPath).EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)) {
            $null = Resolve-PackagePath $target ([string]$inputData.DllPath)
            $runtime = Invoke-RuntimeCleanup $stage ([string]$inputData.DllPath) $cutoff $true
            $results.Add('运行日志：删除 ' + $runtime.Deleted + '，保留 ' + $runtime.Skipped)
            foreach ($errorText in $runtime.Errors) { $results.Add('日志保留：' + $errorText) }
        }
        @{ ArchiveRoot=$archive; Batches=@($rows); Results=@($results.ToArray()) } | ConvertTo-Json -Depth 8 -Compress
        return
    }
    $selected = @($inputData.Selected)
    if ($selected.Count -gt 100) { throw '每次最多归档 100 个批次。' }
    $seen = @{}
    foreach ($selection in $selected) {
        $id = [string]$selection.Id
        if ($id -cnotmatch '^\d{8}-\d{6}-[a-f0-9]{12}$' -or $seen.ContainsKey($id)) { throw '非法或重复批次。' }
        $seen[$id] = $true
    }
    foreach ($selection in $selected) {
        $handles = New-Object 'System.Collections.Generic.List[IO.FileStream]'
        try {
            $id = [string]$selection.Id
            $row = @($rows | Where-Object { $_.Id -ceq $id })
            if ($row.Count -ne 1 -or !$row[0].Eligible -or $row[0].Token -cne [string]$selection.Token) { throw '预览已变化或批次受保护，请重新扫描。' }
            $source = Join-Path $stage $id
            $destination = Join-Path $archive $id
            Assert-Path $source
            Assert-Path $destination
            if (Test-Path -LiteralPath $destination) { throw '已存在同名归档，禁止覆盖。' }
            foreach ($file in @(Tree-Files $source)) {
                $handles.Add([IO.File]::Open($file.FullName, 'Open', 'Read', ([IO.FileShare]::Read -bor [IO.FileShare]::Delete)))
            }
            $fresh = Inspect-Batch (Get-Item -LiteralPath $source -Force)
            if (!$fresh.Eligible -or $fresh.Token -cne $row[0].Token) { throw '批次状态或文件已变化，未归档。' }
            [IO.Directory]::CreateDirectory($archive) | Out-Null
            # 无永久删除；同卷目录重命名失败时保留源。Windows 移动目录前需关闭检查句柄。
            foreach ($handle in $handles) { $handle.Dispose() }
            $handles.Clear()
            Assert-Path $source
            Assert-Path $destination
            if ([IO.Path]::GetDirectoryName($source) -ine $stage -or [IO.Path]::GetDirectoryName($destination) -ine $archive) { throw '路径越界。' }
            [IO.Directory]::Move($source, $destination)
            $results.Add('已归档：' + $source + ' → ' + $destination)
        } catch { $results.Add('未归档：' + [string]$selection.Id + '；' + $_.Exception.Message) }
        finally { foreach ($handle in $handles) { $handle.Dispose() } }
    }
    @{ ArchiveRoot=$archive; Batches=@($rows); Results=@($results.ToArray()) } | ConvertTo-Json -Depth 8 -Compress
} finally { if ($null -ne $lock) { $lock.Dispose() } }
""";
}
