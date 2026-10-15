namespace AdsAutomationLauncher.Services;

/// <summary>复用既有配置、路径和进程校验函数；数据库凭据及原始 SQL 错误始终留在服务器。</summary>
internal static class RemoteDatabaseUpgradeScript
{
    internal const string BackupContent = """
$target=[IO.Path]::GetFullPath($target).TrimEnd('\'); Assert-Safe $target
$stage=Join-Path ([IO.Path]::GetDirectoryName($target)) ('.'+[IO.Path]::GetFileName($target)+'.ads-publish')
Assert-Safe $stage; [IO.Directory]::CreateDirectory($stage)|Out-Null
$gate=[IO.File]::Open((Join-Path $stage 'deploy.lock'),'OpenOrCreate','ReadWrite','None')
try {
 $lease=Join-Path $stage 'release.lock'; Assert-Safe $lease
 if([IO.File]::Exists($lease)){if([IO.File]::ReadAllText($lease) -cne $releaseId){throw 'AnotherReleaseOwnsTarget'}}
 else{$s=[IO.File]::Open($lease,'CreateNew','Write','None');try{$b=[Text.Encoding]::UTF8.GetBytes($releaseId);$s.Write($b,0,$b.Length);$s.Flush($true)}finally{$s.Dispose()}}
 $backup=Join-Path $stage ('release-backup-'+$releaseId+'-'+[Guid]::NewGuid().ToString('N'));Assert-Safe $backup
 $backupPayload=Join-Path $backup 'files';[IO.Directory]::CreateDirectory($backupPayload)|Out-Null
 $manifest=New-Object 'System.Collections.Generic.List[object]';$script:backupBytes=0L
 function Copy-ReleaseDirectory([string]$directory,[int]$depth){
  if($depth -gt 100){throw 'BackupDepthExceeded'}
  foreach($item in @(Get-ChildItem -LiteralPath $directory -Force)){
   Assert-Safe $item.FullName
   if($item.PSIsContainer){Copy-ReleaseDirectory $item.FullName ($depth+1);continue}
   if($manifest.Count -ge 100000 -or ($script:backupBytes+$item.Length) -gt 20GB){throw 'BackupLimitExceeded'}
   $relative=$item.FullName.Substring($target.Length+1);$destination=Join-Path $backupPayload $relative
   [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))|Out-Null
   $input=[IO.File]::Open($item.FullName,'Open','Read','Read');$output=[IO.File]::Open($destination,'CreateNew','Write','None')
   try{$input.CopyTo($output);$output.Flush($true)}finally{$input.Dispose();$output.Dispose()}
   $originalHash=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
   if((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $originalHash){throw 'BackupChanged'}
   $manifest.Add(@{Path=$relative;Sha256=$originalHash;Length=$item.Length});$script:backupBytes+=$item.Length
  }
 }
 if([IO.Directory]::Exists($target)){Copy-ReleaseDirectory $target 0}
 [IO.File]::WriteAllText((Join-Path $backup 'release-backup-manifest.json'),(ConvertTo-Json -InputObject @{ReleaseId=$releaseId;Files=@($manifest.ToArray())} -Depth 8),[Text.UTF8Encoding]::new($false))
 'ReleaseBackupReady'
}finally{$gate.Dispose()}
""";

    internal const string CompleteLeaseContent = """
$target=[IO.Path]::GetFullPath($target).TrimEnd('\'); Assert-Safe $target
$stage=Join-Path ([IO.Path]::GetDirectoryName($target)) ('.'+[IO.Path]::GetFileName($target)+'.ads-publish')
Assert-Safe $stage
if([IO.Directory]::Exists($stage)){
 $gate=[IO.File]::Open((Join-Path $stage 'deploy.lock'),'OpenOrCreate','ReadWrite','None')
 try{$lease=Join-Path $stage 'release.lock';Assert-Safe $lease;if([IO.File]::Exists($lease)){
  if([IO.File]::ReadAllText($lease) -cne $releaseId){throw 'ReleaseOwnerMismatch'}
  [IO.File]::Move($lease,(Join-Path $stage ('release-completed-'+$releaseId+'-'+[Guid]::NewGuid().ToString('N')+'.lock')))
 }}finally{$gate.Dispose()}
}
""";

    internal static string Content
    {
        get
        {
            const string marker = "\ntry {\n    $RequestPath=Full-Path";
            // Git 的 Windows 检出可能使用 CRLF；脚本边界不应依赖源码文件行尾。
            var sql = RemoteSqlExecutionScript.Content.Replace("\r\n", "\n", StringComparison.Ordinal);
            var boundary = sql.IndexOf(marker, StringComparison.Ordinal);
            if (boundary < 0) throw new InvalidOperationException("SQL helper boundary missing");
            return sql[..boundary] + Upgrade;
        }
    }

    private const string Upgrade = """

function Read-UpgradeConfiguration {
    $bytes=[IO.File]::ReadAllBytes($script:request.ConfigurationPath); $hash=Hash-Bytes $bytes
    if($Mode -eq 'Execute' -and $hash -ine [string]$script:request.ExpectedConfigurationHash){throw 'ConfigurationChanged'}
    $config=[Text.UTF8Encoding]::new($false,$true).GetString($bytes).TrimStart([char]0xFEFF)|ConvertFrom-Json
    foreach($property in $config.PSObject.Properties){if($property.Name -cnotin @('ConnectionString','SqlCmdPath','InputCodePage','QueryTimeoutSeconds')){throw 'ConfigurationInvalid'}}
    Add-Type -AssemblyName System.Data
    $connection=[System.Data.SqlClient.SqlConnectionStringBuilder]::new([string](Get-Value $config 'ConnectionString' ''))
    foreach($key in $connection.Keys){if($connection.ShouldSerialize($key) -and $key -notin @('Data Source','Initial Catalog','Integrated Security','User ID','Password','Encrypt','TrustServerCertificate','Connect Timeout')){throw 'ConnectionOptionUnsupported'}}
    if([string]::IsNullOrWhiteSpace($connection.DataSource) -or [string]::IsNullOrWhiteSpace($connection.InitialCatalog) -or $connection.ConnectTimeout -lt 1 -or $connection.ConnectTimeout -gt 300){throw 'ConfigurationInvalid'}
    if($connection.IntegratedSecurity){if($connection.ShouldSerialize('User ID') -or $connection.ShouldSerialize('Password')){throw 'ConnectionOptionUnsupported'}}
    elseif([string]::IsNullOrWhiteSpace($connection.UserID) -or [string]::IsNullOrEmpty($connection.Password)){throw 'ConfigurationInvalid'}
    $timeout=[int](Get-Value $config 'QueryTimeoutSeconds' 300);if($timeout -lt 1 -or $timeout -gt 86400){throw 'ConfigurationInvalid'}
    $pathHash=Hash-Bytes ([Text.Encoding]::UTF8.GetBytes($script:request.ConfigurationPath.ToUpperInvariant()))
    $stateDirectory=Join-Path ([IO.Path]::GetDirectoryName($script:request.ConfigurationPath)) ('.sql-runner-state-'+$pathHash.Substring(0,16));Assert-SafePath $stateDirectory
    # 本入口使用服务器自带 ADO.NET；兼容旧配置字段，不依赖 sqlcmd 子进程。
    return [pscustomobject]@{Hash=$hash;Connection=$connection;QueryTimeout=$timeout;StateDirectory=$stateDirectory}
}
function New-DbCommand([string]$sql, $transaction=$null) {
    $command=$script:db.CreateCommand(); $command.CommandText=$sql; $command.CommandTimeout=$(if($Mode -eq 'Execute'){$script:context.QueryTimeout}else{30})
    if ($null -ne $transaction) { $command.Transaction=$transaction }
    return $command
}
function Db-Scalar([string]$sql) {
    $command=New-DbCommand $sql
    try { return $command.ExecuteScalar() } finally { $command.Dispose() }
}
function Check-Database {
    $script:db=New-Object System.Data.SqlClient.SqlConnection($script:context.Connection.ConnectionString)
    $script:db.Open()
    $actualServer=[string](Db-Scalar "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))")
    $actualDatabase=[string](Db-Scalar 'SELECT DB_NAME()')
    if ($actualServer -ine [string]$script:request.ExpectedServer -or $actualDatabase -cne [string]$script:request.ExpectedDatabase) { throw 'TargetMismatch' }
    if ([string](Db-Scalar "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('MachineName'))") -ine $env:COMPUTERNAME) { throw 'RemoteDatabaseUnsupported' }
    $command=New-DbCommand "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'AdsLauncher.BackendRelease',@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=0; SELECT @r;"
    try { if ([int]$command.ExecuteScalar() -lt 0) { throw 'DatabaseBusy' } } finally { $command.Dispose() }
}
function Read-Migration($migration) {
    $path=Relative-Path $script:request.InputDirectory ([string]$migration.Id+'.sql')
    if ((Hash-File $path) -ine [string]$migration.Sha256) { throw 'MigrationHashMismatch' }
    $text=[Text.UTF8Encoding]::new($false,$true).GetString([IO.File]::ReadAllBytes($path)).TrimStart([char]0xFEFF)
    # 只支持经版本清单审核的普通增量。事务、动态 SQL、改库和破坏性命令转人工流程。
    $pattern='(?s)''(?:''''|[^''])*''|"(?:""|[^"])*"|\[(?:\]\]|[^\]])*\]|/\*.*?\*/|--[^\r\n]*'
    $masked=[regex]::Replace($text,$pattern,{param($m) [regex]::Replace($m.Value,'[^\r\n]',' ')})
    if ($masked -match '(?im)^\s*(?::|!!|GO\s+\d|(?:QUIT|EXIT|RESET)\b)' -or
        $masked -match '(?i)\b(?:COMMIT|ROLLBACK|SAVE\s+TRAN|BEGIN\s+(?:DISTRIBUTED\s+)?TRAN(?:SACTION)?|USE|DROP|DROP_EXISTING|TRUNCATE|INSERT|INTO|DELETE|UPDATE|MERGE|EXEC(?:UTE)?|BACKUP|RESTORE|GRANT|DENY|REVOKE|BULK|OPENROWSET|ALTER\s+(?!TABLE\b)|NOCHECK|DISABLE|SWITCH|CREATE\s+(?!(?:TABLE|(?:UNIQUE\s+)?(?:CLUSTERED\s+|NONCLUSTERED\s+)?INDEX)\b))\b') { throw 'MigrationRequiresManualReview' }
    # GO 仅在掩码后的独立行处分批，字符串/注释中的 GO 不会被拆开。
    $lines=[regex]::Split($text,'\r?\n'); $masks=[regex]::Split($masked,'\r?\n')
    $batches=New-Object 'System.Collections.Generic.List[string]'; $buffer=New-Object Text.StringBuilder
    for ($i=0;$i -lt $lines.Length;$i++) {
        if ($masks[$i].Trim() -ieq 'GO') { if ($buffer.Length) { $batches.Add($buffer.ToString()); [void]$buffer.Clear() } }
        else { [void]$buffer.AppendLine($lines[$i]) }
    }
    if ($buffer.Length) { $batches.Add($buffer.ToString()) }
    if (!$text.Trim() -or !$batches.Count) { throw 'EmptyMigration' }
    return ,$batches.ToArray()
}
function Migration-Hash($migration) {
    if ([int](Db-Scalar "SELECT CASE WHEN OBJECT_ID(N'dbo.__AdsLauncherMigrations',N'U') IS NULL THEN 0 ELSE 1 END") -eq 0) { return '' }
    $command=New-DbCommand 'SELECT Sha256 FROM dbo.__AdsLauncherMigrations WHERE MigrationId=@id'
    [void]$command.Parameters.AddWithValue('@id',[string]$migration.Id)
    try { $value=$command.ExecuteScalar(); if ($null -eq $value -or $value -is [DBNull]) { return '' }; return [string]$value } finally { $command.Dispose() }
}
$script:db=$null; $gate=$null; $transaction=$null; $commitUncertain=$false; $claimed=$false
try {
    $RequestPath=Full-Path $RequestPath; Assert-SafePath $RequestPath
    $script:request=[IO.File]::ReadAllText($RequestPath,[Text.Encoding]::UTF8)|ConvertFrom-Json
    Check-Request
    Assert-SafePath (Full-Path $script:request.InputDirectory)
    if (!(Is-Inside $script:request.InputDirectory $script:request.ExecutionDirectory)) { throw 'InputOutsideExecution' }
    $script:context=Read-UpgradeConfiguration
    $backupRoot=Full-Path $script:request.BackupDirectory; Assert-SafePath $backupRoot
    if ((Is-Inside $backupRoot $script:request.RemoteDirectory) -or !(Test-Path -LiteralPath $backupRoot -PathType Container)) { throw 'BackupDirectoryInvalid' }
    $gate=Lock-Configuration $script:context.StateDirectory
    Assert-PreviousCompleted $script:context.StateDirectory
    Check-Database
    if ($Mode -eq 'Query') {
        $script:record=[IO.File]::ReadAllText((Join-Path $script:request.ExecutionDirectory 'status.json'),[Text.Encoding]::UTF8)|ConvertFrom-Json
        if ($script:record.RequestId -cne $script:request.RequestId -or $script:record.RequestFingerprint -cne (Request-Fingerprint)) { throw 'IdentityMismatch' }
        if ($script:record.State -notin @('Succeeded','Failed')) {
            if (Same-Process ([int]$script:record.WorkerPid) ([long]$script:record.WorkerCreatedUtcTicks)) { $script:record.State='Pending' }
            else {
                $complete=(![string]::IsNullOrWhiteSpace([string]$script:record.BackupPath) -and [IO.File]::Exists([string]$script:record.BackupPath))
                foreach ($migration in @($script:request.Migrations)) { if ((Migration-Hash $migration) -ine [string]$migration.Sha256) { $complete=$false } }
                if ($complete) { $script:record.State='Succeeded'; $script:record.Message='数据库迁移历史已确认全部成功。'; Save-Record }
                else { $script:record.State='Pending'; $script:record.Message='仍有迁移结果不确定，请核查原请求；未重新执行。' }
            }
        }
    } else {
        # 全部 SQL 在备份和任何数据库结构变化前完成哈希及执行契约检查。
        $prepared=New-Object 'System.Collections.Generic.List[object]'
        foreach ($migration in @($script:request.Migrations)) {
            $batches=Read-Migration $migration
            $existing=Migration-Hash $migration
            if ($existing -and $existing -ine [string]$migration.Sha256) { throw 'AppliedMigrationChanged' }
            $prepared.Add([pscustomobject]@{ Migration=$migration; Batches=$batches; Applied=[bool]$existing })
        }
        if ($Mode -eq 'Preflight') {
            $script:record=[ordered]@{ RequestId=$script:request.RequestId; State='Ready'; Message='实例、数据库和增量清单已核对。'; ConfigurationHash=$script:context.Hash; Pending=$false; Success=$true }
        } else {
            if ((Hash-File $script:request.ConfigurationPath) -ine $script:request.ExpectedConfigurationHash) { throw 'ConfigurationChanged' }
            $claim=Join-Path $script:request.ExecutionDirectory 'claim.json'
            Write-NewJson $claim ([ordered]@{ RequestId=$script:request.RequestId; PlanHash=$script:request.PlanHash }); $claimed=$true
            $script:record=[ordered]@{ RequestId=$script:request.RequestId; State='Running'; Message='已登记，正在备份数据库。'; RemoteRunDirectory=$script:request.ExecutionDirectory; RequestFingerprint=(Request-Fingerprint); WorkerPid=$PID; WorkerCreatedUtcTicks=[Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks; ConfigurationHash=$script:context.Hash; BackupPath=''; Pending=$false; Success=$false }
            Save-Record
            Write-AtomicJson (Join-Path $script:context.StateDirectory 'active.json') ([ordered]@{RequestId=$script:request.RequestId; ExecutionDirectory=$script:request.ExecutionDirectory})
            $backupRoot=Full-Path $script:request.BackupDirectory; Assert-SafePath $backupRoot
            if (Is-Inside $backupRoot $script:request.RemoteDirectory) { throw 'BackupInsideTarget' }
            if (![IO.Directory]::Exists($backupRoot)) { throw 'BackupDirectoryMissing' }
            $backup=Join-Path $backupRoot ('backend-'+$script:request.RequestId+'.bak')
            if ([IO.File]::Exists($backup)) { throw 'BackupExists' }
            $database='['+([string]$script:request.ExpectedDatabase).Replace(']',']]')+']'
            $command=New-DbCommand ('BACKUP DATABASE '+$database+' TO DISK=@path WITH COPY_ONLY,CHECKSUM')
            [void]$command.Parameters.AddWithValue('@path',$backup)
            try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
            $command=New-DbCommand 'RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM'
            [void]$command.Parameters.AddWithValue('@path',$backup)
            try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
            $script:record.BackupPath=$backup; $script:record.Message='备份校验完成，正在执行缺少的迁移。'; Save-Record
            # 记录表只在备份之后创建；每条迁移与自身成功记录在同一事务提交。
            if (@($script:request.Migrations).Count -gt 0) {
                $command=New-DbCommand "IF OBJECT_ID(N'dbo.__AdsLauncherMigrations',N'U') IS NULL CREATE TABLE dbo.__AdsLauncherMigrations(MigrationId nvarchar(100) NOT NULL PRIMARY KEY,Sha256 char(64) NOT NULL,ReleaseId uniqueidentifier NOT NULL,AppliedUtc datetime2 NOT NULL);"
                try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
            }
            foreach ($item in $prepared) {
                if ($item.Applied) { continue }
                $transaction=$script:db.BeginTransaction()
                $command=New-DbCommand 'SET XACT_ABORT ON;' $transaction
                try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
                foreach ($batch in $item.Batches) {
                    if ([string]::IsNullOrWhiteSpace($batch)) { continue }
                    $command=New-DbCommand $batch $transaction
                    try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
                }
                $command=New-DbCommand 'INSERT INTO dbo.__AdsLauncherMigrations(MigrationId,Sha256,ReleaseId,AppliedUtc) VALUES(@id,@hash,@release,SYSUTCDATETIME())' $transaction
                [void]$command.Parameters.AddWithValue('@id',[string]$item.Migration.Id); [void]$command.Parameters.AddWithValue('@hash',[string]$item.Migration.Sha256); [void]$command.Parameters.AddWithValue('@release',[Guid]$script:request.ReleaseId)
                try { [void]$command.ExecuteNonQuery() } finally { $command.Dispose() }
                $commitUncertain=$true; $transaction.Commit(); $transaction.Dispose(); $transaction=$null
                if ((Migration-Hash $item.Migration) -ine [string]$item.Migration.Sha256) { throw 'CommitUncertain' }
                $commitUncertain=$false
            }
            $script:record.State='Succeeded'; $script:record.Message='数据库备份校验及增量升级完成。'; Save-Record
        }
    }
} catch {
    if ($null -ne $transaction) { try { $transaction.Rollback() } catch { $commitUncertain=$true }; $transaction.Dispose() }
    $state=$(if($Mode -eq 'Query' -or $commitUncertain){'Pending'}else{'Failed'})
    $message=$(if($state -eq 'Pending'){'数据库结果待核查，未重新执行 SQL。'}else{'数据库预检、备份或升级未通过，后续服务未发布。请技术核查服务器。'})
    if ($claimed -and $null -ne $script:record) { $script:record.State=$state; $script:record.Message=$message; $script:record.Pending=($state -eq 'Pending'); $script:record.Success=$false }
    else { $script:record=[ordered]@{ RequestId=$(if($script:request){$script:request.RequestId}else{''}); State=$state; Message=$message; Pending=($state -eq 'Pending'); Success=$false } }
    if ($claimed) { try { Save-Record } catch { $script:record.State='Pending'; $script:record.Pending=$true } }
} finally {
    if ($null -ne $script:db) { $script:db.Dispose() }
    if ($null -ne $gate) { $gate.Dispose() }
}
$script:record.Success=($script:record.State -in @('Ready','Succeeded'))
$script:record.Pending=($script:record.State -in @('Running','Pending'))
ConvertTo-Json -InputObject $script:record -Depth 10 -Compress
""";
}
