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

/// <summary>仅归档所选目标的已结束历史发布批次；同卷移动可恢复，不永久删除或释放磁盘空间。</summary>
internal static class RemotePublishCleanupManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    internal static PublishCleanupResult Scan(RemotePublishSettings settings) => Execute(settings, []);

    internal static PublishCleanupResult Archive(RemotePublishSettings settings, IReadOnlyList<PublishCleanupBatch> selected)
    {
        if (selected.Count == 0 || selected.Count > 100 || selected.Any(batch => !batch.Eligible ||
            !Regex.IsMatch(batch.Id, @"^\d{8}-\d{6}-[a-f0-9]{12}$") || !Regex.IsMatch(batch.Token, "^[A-F0-9]{64}$")) ||
            selected.Select(batch => batch.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Count)
            throw new InvalidOperationException("请重新扫描并选择 1–100 个可归档批次。");
        return Execute(settings, selected);
    }

    private static PublishCleanupResult Execute(RemotePublishSettings settings, IReadOnlyList<PublishCleanupBatch> selected)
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
            Selected = selected.Select(batch => new { batch.Id, batch.Token }).ToArray()
        });
        var script = "$inputJson = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(input)) + "'))\n" + Script;
        using var connection = new RemotePublishManager.RemoteConnection(snapshot, _ => false);
        connection.Ssh.Connect();
        using var command = connection.Ssh.CreateCommand(BuildCommand(script));
        command.CommandTimeout = TimeSpan.FromMinutes(5);
        try
        {
            var output = command.Execute();
            if (command.ExitStatus != 0)
                throw new IOException(string.IsNullOrWhiteSpace(command.Error) ? "服务器未返回成功状态。" : command.Error.Trim());
            return JsonSerializer.Deserialize<PublishCleanupResult>(output.TrimStart('\uFEFF'), JsonOptions)
                ?? throw new IOException("服务器未返回有效清理结果。");
        }
        catch (Exception ex) when (selected.Count > 0)
        {
            // 断线可能发生在移动之后；不能自动重发或把客户端异常解释为未执行。
            throw new IOException("归档结果待核查，请重新扫描，并检查 history-archive 目录；不要直接重试。" + ex.Message, ex);
        }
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

    internal const string Script = """
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version 2
$inputData = $inputJson | ConvertFrom-Json
$cutoff = [DateTime]::UtcNow.AddHours(-72)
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
        if ($row.State -ne 'Succeeded') { throw '失败、进行中或结果待确认，保留原处。' }
        $restart = $request.PSObject.Properties.Name -contains 'RestartOnly' -and [bool]$request.RestartOnly
        $row.Publication = !$restart
        if ($updated -ge $cutoff) { throw '最近 72 小时的批次，保留原处。' }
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
        $allowedFiles = @('request.json','status.json','deploy.ps1','package.zip','backup-manifest.json','cleanup-runtime-logs.ps1','cleanup-status.json')
        foreach ($entry in @(Get-ChildItem -LiteralPath $row.Path -Force)) {
            if (($entry.PSIsContainer -and $entry.Name -notin @('payload','backup')) -or
                (!$entry.PSIsContainer -and $entry.Name -notin $allowedFiles)) { throw '含未知文件或失败恢复目录，保留原处。' }
        }
        if (!$restart) {
            if (!(Test-Path -LiteralPath (Join-Path $row.Path 'package.zip') -PathType Leaf) -or
                !(Test-Path -LiteralPath (Join-Path $row.Path 'payload') -PathType Container)) { throw '发布包或解压目录缺失。' }
            $null = Read-Json (Join-Path $row.Path 'backup-manifest.json')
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
        $row.Reason = '可归档（同盘，不释放空间）'
    } catch { $row.Reason = $_.Exception.Message }
    return $row
}
function Scan-Batches {
    $rows = @(foreach ($directory in @(Get-ChildItem -LiteralPath $stage -Directory -Force)) {
        # runtime、runtime-archive、history-archive 及未知目录从不递归扫描或移动。
        if ($directory.Name -cmatch '^\d{8}-\d{6}-[a-f0-9]{12}$') { Inspect-Batch $directory }
    })
    $latestIds = @($rows | Where-Object { $_.State -eq 'Succeeded' -and $_.Publication } |
        Sort-Object UpdatedUtc -Descending | Select-Object -First 2 -ExpandProperty Id)
    foreach ($row in $rows) {
        if ($latestIds -contains $row.Id) { $row.Eligible=$false; $row.Reason='保留最近两次成功发布，用于恢复。' }
    }
    return $rows
}

$target = [IO.Path]::GetFullPath([string]$inputData.Target).TrimEnd('\')
Assert-Path $target
if ($target -eq [IO.Path]::GetPathRoot($target).TrimEnd('\')) { throw '目标不能是磁盘根目录。' }
$stage = Join-Path ([IO.Path]::GetDirectoryName($target)) ('.' + [IO.Path]::GetFileName($target) + '.ads-publish')
$archive = Join-Path $stage 'history-archive'
Assert-Path $stage
Assert-Path $archive
$results = New-Object 'System.Collections.Generic.List[string]'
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
