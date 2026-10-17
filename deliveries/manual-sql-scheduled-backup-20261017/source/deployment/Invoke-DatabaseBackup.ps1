[CmdletBinding()]
param(
    [ValidateSet('Auto','Full','Differential')][string]$Mode = 'Auto',
    [string]$ConfigurationPath = 'D:\AdsLauncherServer\data\sql-runner.json',
    [string]$BackupDirectory = 'D:\SqlBack\LauncherSelfCheck-20261016-a5d8196f',
    [string]$StateDirectory = 'D:\AdsLauncherServer\data\scheduled-backup',
    [long]$MinimumReserveBytes = 32212254720
)

function Stop-DatabaseBackup {
    param([string]$Code)
    $errorObject = [InvalidOperationException]::new($Code)
    $errorObject.Data['DatabaseBackupCode'] = $Code
    throw $errorObject
}

function Assert-DatabaseBackupPath {
    param([string]$Path, [switch]$ExistingDirectory)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not [IO.Path]::IsPathRooted($Path)) { Stop-DatabaseBackup 'InvalidPath' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full.Length -le [IO.Path]::GetPathRoot($full).TrimEnd('\').Length -or $full.StartsWith('\\')) { Stop-DatabaseBackup 'InvalidPath' }
    $part = $full
    while ($part) {
        if (Test-Path -LiteralPath $part) {
            if (((Get-Item -LiteralPath $part -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Stop-DatabaseBackup 'ReparsePointRejected' }
        }
        $parent = [IO.Path]::GetDirectoryName($part)
        if ($parent -eq $part) { break }
        $part = $parent
    }
    if ($ExistingDirectory -and -not [IO.Directory]::Exists($full)) { Stop-DatabaseBackup 'BackupDirectoryMissing' }
    return $full
}

function Get-DatabaseBackupDay {
    param([DateTimeOffset]$Utc)
    $zone = [TimeZoneInfo]::FindSystemTimeZoneById('Singapore Standard Time')
    return [TimeZoneInfo]::ConvertTime($Utc.ToUniversalTime(), $zone).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
}

function Write-DatabaseBackupRecord {
    param([string]$Directory, [string]$Name, [object]$Record)
    if ($Name -notmatch '^[A-Za-z0-9_-]+\.json$') { Stop-DatabaseBackup 'InvalidRecordName' }
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($Record | ConvertTo-Json -Depth 12 -Compress))
    $file = [IO.File]::Open((Join-Path $Directory $Name), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
    try { $file.Write($bytes, 0, $bytes.Length); $file.Flush($true) } finally { $file.Dispose() }
}

function Get-DatabaseBackupBase {
    param([string]$StateDirectory, [string]$BackupDirectory)
    $records = @()
    foreach ($path in [IO.Directory]::GetFiles($StateDirectory, '*-succeeded.json')) {
        if (([IO.FileInfo]$path).Length -gt 1048576) { Stop-DatabaseBackup 'InvalidStateRecord' }
        try { $record = [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8) | ConvertFrom-Json -ErrorAction Stop }
        catch { Stop-DatabaseBackup 'InvalidStateRecord' }
        if ($record.SchemaVersion -ne 1 -or $record.RecordKind -ne 'Result') { Stop-DatabaseBackup 'InvalidStateRecord' }
        if ($record.Status -eq 'Succeeded' -and $record.Verified -eq $true -and $record.BackupType -eq 'Full' -and
            $record.Server -ieq 'iZyuvp8t0uyqweZ\SQLEXPRESS' -and $record.Database -ceq 'EDY_DEV') {
            $parent = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath([string]$record.BackupPath))
            if ($parent -ine $BackupDirectory) { Stop-DatabaseBackup 'BaseOutsideBackupDirectory' }
            $records += $record
        }
    }
    return @($records | Sort-Object CompletedUtc -Descending | Select-Object -First 1)
}

function Test-DatabaseBackupBase {
    param([object]$Base, [object]$Metadata)
    return $null -ne $Base -and [IO.File]::Exists([string]$Base.BackupPath) -and
        ([IO.FileInfo]$Base.BackupPath).Length -eq [long]$Base.Bytes -and
        [string]$Base.BackupSetId -ceq [string]$Metadata.CurrentFullId -and
        [string]$Base.CheckpointLsn -ceq [string]$Metadata.CurrentFullLsn -and
        [string]$Base.BackupSetGuid -ieq [string]$Metadata.CurrentFullGuid
}

function Get-DatabaseBackupDecision {
    param([string]$Mode, [string]$DaySingapore, [object]$Base, [object]$Metadata)
    $valid = Test-DatabaseBackupBase $Base $Metadata
    if ($Mode -eq 'Full') { return [pscustomobject]@{ Type='Full'; Reason='RequestedFull'; Base=$null } }
    if ($Mode -eq 'Differential') {
        if ($null -eq $Base) { Stop-DatabaseBackup 'VerifiedBaseMissing' }
        if (-not $valid) { Stop-DatabaseBackup 'BaseChanged' }
        return [pscustomobject]@{ Type='Differential'; Reason='RequestedDifferential'; Base=$Base }
    }
    if ($null -eq $Base) { return [pscustomobject]@{ Type='Full'; Reason='VerifiedBaseMissing'; Base=$null } }
    if ($Base.DaySingapore -cne $DaySingapore) { return [pscustomobject]@{ Type='Full'; Reason='DailyFullRequired'; Base=$null } }
    if (-not $valid) { return [pscustomobject]@{ Type='Full'; Reason='BaseChangedRebuild'; Base=$null } }
    return [pscustomobject]@{ Type='Differential'; Reason='VerifiedDailyBase'; Base=$Base }
}

function Assert-DatabaseBackupEvidence {
    param([object]$Evidence, [string]$Type, [object]$Base)
    $history = $Evidence.History; $header = $Evidence.Header
    $expectedType = if ($Type -eq 'Full') { 'D' } else { 'I' }
    $expectedHeader = if ($Type -eq 'Full') { 1 } else { 5 }
    if ($null -eq $history -or $null -eq $header -or $history.DatabaseName -cne 'EDY_DEV' -or $header.DatabaseName -cne 'EDY_DEV' -or
        $history.Type -cne $expectedType -or $header.BackupType -ne $expectedHeader -or $history.Position -ne 1 -or $header.Position -ne 1 -or
        $history.IsCopyOnly -ne $false -or $header.IsCopyOnly -ne $false -or $history.HasChecksums -ne $true -or $header.HasBackupChecksums -ne $true -or
        $history.IsDamaged -ne $false -or $header.IsDamaged -ne $false -or [long]$history.BackupSetId -le 0 -or
        [string]::IsNullOrWhiteSpace([string]$history.CheckpointLsn) -or [string]::IsNullOrWhiteSpace([string]$history.BackupSetGuid) -or
        [string]$history.CheckpointLsn -cne [string]$header.CheckpointLSN -or [string]$history.BackupSetGuid -ine [string]$header.BackupSetGUID) {
        Stop-DatabaseBackup 'BackupEvidenceMismatch'
    }
    if ($Type -eq 'Differential') {
        foreach ($item in @($history, $header)) {
            if ([string]$item.DatabaseBackupLsn -cne [string]$Base.CheckpointLsn -or [string]$item.DifferentialBaseLsn -cne [string]$Base.CheckpointLsn -or
                [string]$item.DifferentialBaseGuid -ine [string]$Base.BackupSetGuid) { Stop-DatabaseBackup 'DifferentialBaseMismatch' }
        }
    }
}

function New-DatabaseBackupProvider {
    param([string]$ConfigurationPath)
    $configuration = Assert-DatabaseBackupPath $ConfigurationPath
    if (-not [IO.File]::Exists($configuration) -or ([IO.FileInfo]$configuration).Length -gt 65536) { Stop-DatabaseBackup 'ConfigurationUnavailable' }
    $config = [IO.File]::ReadAllText($configuration, [Text.Encoding]::UTF8) | ConvertFrom-Json -ErrorAction Stop
    $builder = [Data.SqlClient.SqlConnectionStringBuilder]::new([string]$config.ConnectionString)
    if ($builder.InitialCatalog -cne 'EDY_DEV') { Stop-DatabaseBackup 'DatabaseIdentityMismatch' }
    $builder.PersistSecurityInfo = $false; $builder.set_ApplicationName('AdsLauncher Scheduled Database Backup')
    $connection = [Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $config = $null; $builder = $null
    try { $connection.Open() } catch { $connection.Dispose(); Stop-DatabaseBackup 'DatabaseConnectionFailed' }
    $query = {
        param([string]$Sql, [hashtable]$Values=@{}, [int]$Timeout=60)
        $command = $connection.CreateCommand(); $command.CommandText=$Sql; $command.CommandTimeout=$Timeout
        foreach ($key in $Values.Keys) { [void]$command.Parameters.AddWithValue($key,$Values[$key]) }
        try {
            $reader=$command.ExecuteReader(); $rows=[Collections.Generic.List[object]]::new()
            try { while($reader.Read()) { $row=[ordered]@{}; for($i=0;$i -lt $reader.FieldCount;$i++){ $value=$reader.GetValue($i); if($value -is [DBNull]){$value=$null};$row[$reader.GetName($i)]=$value };$rows.Add([pscustomobject]$row) } }
            finally { $reader.Dispose() }
            return $rows.ToArray()
        } finally { $command.Dispose() }
    }.GetNewClosure()
    $metadata = {
        $rows=@(& $query @'
SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) ServerName,DB_NAME() DatabaseName,
 (SELECT SUM(CONVERT(bigint,size)*8192) FROM sys.database_files WHERE type=0) DataBytes,
 b.backup_set_id CurrentFullId,CONVERT(varchar(50),b.checkpoint_lsn) CurrentFullLsn,CONVERT(varchar(36),b.backup_set_uuid) CurrentFullGuid
FROM (SELECT 1 n) seed OUTER APPLY (SELECT TOP(1) backup_set_id,checkpoint_lsn,backup_set_uuid FROM msdb.dbo.backupset
 WHERE database_name=DB_NAME() AND type='D' AND is_copy_only=0 ORDER BY backup_finish_date DESC,backup_set_id DESC) b;
'@)
        if($rows.Count -ne 1){Stop-DatabaseBackup 'MetadataUnavailable'};return $rows[0]
    }.GetNewClosure()
    $backup = {
        param([string]$File,[string]$Type)
        $sql='BACKUP DATABASE [EDY_DEV] TO DISK=@path WITH NOFORMAT, NOINIT, CHECKSUM'
        if($Type -eq 'Differential'){$sql+=', DIFFERENTIAL'}elseif($Type -ne 'Full'){Stop-DatabaseBackup 'InvalidBackupType'}
        $null=& $query ($sql+';') @{ '@path'=$File } 3600
    }.GetNewClosure()
    $verify = {param([string]$File) $null=& $query 'RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;' @{ '@path'=$File } 3600}.GetNewClosure()
    $inspect = {
        param([string]$File)
        $rows=@(& $query @'
SELECT b.backup_set_id BackupSetId,b.database_name DatabaseName,b.type Type,b.position Position,b.is_copy_only IsCopyOnly,
 b.has_backup_checksums HasChecksums,b.is_damaged IsDamaged,CONVERT(varchar(50),b.checkpoint_lsn) CheckpointLsn,
 CONVERT(varchar(36),b.backup_set_uuid) BackupSetGuid,CONVERT(varchar(50),b.database_backup_lsn) DatabaseBackupLsn,
 CONVERT(varchar(50),b.differential_base_lsn) DifferentialBaseLsn,CONVERT(varchar(36),b.differential_base_guid) DifferentialBaseGuid,b.backup_size BackupSize
FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m ON m.media_set_id=b.media_set_id
WHERE b.database_name=N'EDY_DEV' AND m.physical_device_name=@path;
'@ @{ '@path'=$File })
        $headers=@(& $query 'RESTORE HEADERONLY FROM DISK=@path;' @{ '@path'=$File })
        if($rows.Count -ne 1 -or $headers.Count -ne 1){Stop-DatabaseBackup 'BackupEvidenceMismatch'}
        return [pscustomobject]@{History=$rows[0];Header=$headers[0]}
    }.GetNewClosure()
    return [pscustomobject]@{GetMetadata=$metadata;Backup=$backup;Verify=$verify;Inspect=$inspect;Dispose={$connection.Dispose()}.GetNewClosure()}
}

function Invoke-DatabaseBackupRun {
    [CmdletBinding()]
    param(
        [ValidateSet('Auto','Full','Differential')][string]$Mode='Auto',
        [string]$ConfigurationPath='D:\AdsLauncherServer\data\sql-runner.json',
        [string]$BackupDirectory='D:\SqlBack\LauncherSelfCheck-20261016-a5d8196f',
        [string]$StateDirectory='D:\AdsLauncherServer\data\scheduled-backup',
        [long]$MinimumReserveBytes=32212254720,
        [DateTimeOffset]$NowUtc=[DateTimeOffset]::UtcNow,
        [object]$Provider=$null,
        [scriptblock]$FreeBytesProvider={param($Directory) ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($Directory))).AvailableFreeSpace}
    )
    $runId=$NowUtc.ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ')+'-'+[Guid]::NewGuid().ToString('N')
    $result=[ordered]@{SchemaVersion=1;RecordKind='Result';RunId=$runId;StartedUtc=$NowUtc.ToUniversalTime().ToString('o');CompletedUtc=$null;
        DaySingapore=(Get-DatabaseBackupDay $NowUtc);RequestedMode=$Mode;BackupType=$null;Status='Failed';Code='Initializing';Success=$false;Verified=$false;
        Server='iZyuvp8t0uyqweZ\SQLEXPRESS';Database='EDY_DEV';BackupPath=$null;Bytes=0;BackupSetId=$null;CheckpointLsn=$null;BackupSetGuid=$null;
        BaseBackupSetId=$null;BaseCheckpointLsn=$null;BaseBackupSetGuid=$null;Stage='Initializing'}
    $lock=$null;$adapter=$Provider;$directoryReady=$false
    try {
        if($MinimumReserveBytes -lt 0){Stop-DatabaseBackup 'InvalidReserve'}
        $StateDirectory=Assert-DatabaseBackupPath $StateDirectory
        $BackupDirectory=Assert-DatabaseBackupPath $BackupDirectory -ExistingDirectory
        [void][IO.Directory]::CreateDirectory($StateDirectory);$StateDirectory=Assert-DatabaseBackupPath $StateDirectory -ExistingDirectory;$directoryReady=$true
        try{$lock=[IO.File]::Open((Join-Path $StateDirectory 'backup.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)}
        catch{
            $inner=$_.Exception;while($inner.InnerException){$inner=$inner.InnerException}
            if($inner -is [IO.IOException] -and (($inner.HResult -band 65535) -in @(32,33))){$result.Status='Skipped';$result.Code='AlreadyRunning';$result.CompletedUtc=[DateTimeOffset]::UtcNow.ToString('o');Write-DatabaseBackupRecord $StateDirectory ($runId+'-skipped.json') $result;return [pscustomobject]$result}
            Stop-DatabaseBackup 'LockUnavailable'
        }
        Write-DatabaseBackupRecord $StateDirectory ($runId+'-started.json') ([ordered]@{SchemaVersion=1;RecordKind='Started';RunId=$runId;StartedUtc=$result.StartedUtc;RequestedMode=$Mode;DaySingapore=$result.DaySingapore})
        $result.Stage='Metadata';if($null -eq $adapter){$adapter=New-DatabaseBackupProvider $ConfigurationPath}
        $metadata=& $adapter.GetMetadata
        if($metadata.ServerName -ine $result.Server -or $metadata.DatabaseName -cne $result.Database){Stop-DatabaseBackup 'DatabaseIdentityMismatch'}
        if([long]$metadata.DataBytes -le 0){Stop-DatabaseBackup 'InvalidSizeEstimate'}
        $base=@(Get-DatabaseBackupBase $StateDirectory $BackupDirectory);$base=if($base.Count){$base[0]}else{$null}
        $decision=Get-DatabaseBackupDecision $Mode $result.DaySingapore $base $metadata
        $result.BackupType=$decision.Type;$result.Code=$decision.Reason
        if($decision.Base){$result.BaseBackupSetId=$decision.Base.BackupSetId;$result.BaseCheckpointLsn=$decision.Base.CheckpointLsn;$result.BaseBackupSetGuid=$decision.Base.BackupSetGuid}
        $result.Stage='SpaceCheck';$estimate=[long]$metadata.DataBytes;$reserve=[Math]::Max($MinimumReserveBytes,2*$estimate);$required=$estimate+$reserve
        if([long](& $FreeBytesProvider $BackupDirectory) -lt $required){Stop-DatabaseBackup 'InsufficientSpace'}
        $result.BackupPath=Join-Path $BackupDirectory ('EDY_DEV-'+$decision.Type.ToLowerInvariant()+'-'+$runId+'.bak')
        $reserved=[IO.File]::Open($result.BackupPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None);$reserved.Dispose()
        $result.Stage='Backup';$null=& $adapter.Backup $result.BackupPath $decision.Type
        $result.Stage='Verify';$null=& $adapter.Verify $result.BackupPath
        $result.Stage='Evidence';$evidence=& $adapter.Inspect $result.BackupPath
        Assert-DatabaseBackupEvidence $evidence $decision.Type $decision.Base
        $result.Bytes=([IO.FileInfo]$result.BackupPath).Length;if($result.Bytes -le 0){Stop-DatabaseBackup 'EmptyBackup'}
        $history=$evidence.History;$result.BackupSetId=$history.BackupSetId;$result.CheckpointLsn=[string]$history.CheckpointLsn;$result.BackupSetGuid=[string]$history.BackupSetGuid
        $after=& $adapter.GetMetadata
        if($after.ServerName -ine $result.Server -or $after.DatabaseName -cne $result.Database){Stop-DatabaseBackup 'DatabaseIdentityMismatch'}
        $expectedBase=if($decision.Type -eq 'Full'){[pscustomobject]@{BackupPath=$result.BackupPath;Bytes=$result.Bytes;BackupSetId=$result.BackupSetId;CheckpointLsn=$result.CheckpointLsn;BackupSetGuid=$result.BackupSetGuid}}else{$decision.Base}
        if(-not(Test-DatabaseBackupBase $expectedBase $after)){Stop-DatabaseBackup 'BaseChangedAfterBackup'}
        $result.Status='Succeeded';$result.Success=$true;$result.Verified=$true;$result.Stage='Complete';$result.CompletedUtc=[DateTimeOffset]::UtcNow.ToString('o')
        Write-DatabaseBackupRecord $StateDirectory ($runId+'-succeeded.json') $result
        return [pscustomobject]$result
    } catch {
        $failure=$_.Exception;while($failure.InnerException -and -not $failure.Data.Contains('DatabaseBackupCode')){$failure=$failure.InnerException}
        $result.Code=if($failure.Data.Contains('DatabaseBackupCode')){[string]$failure.Data['DatabaseBackupCode']}else{[string]$result.Stage+'Failed'}
        $result.Status='Failed';$result.Success=$false;$result.Verified=$false;$result.CompletedUtc=[DateTimeOffset]::UtcNow.ToString('o')
        if($directoryReady){try{Write-DatabaseBackupRecord $StateDirectory ($runId+'-failed.json') $result}catch{$result.Code='StateUnavailable'}}
        return [pscustomobject]$result
    } finally {
        if($null -ne $adapter -and $adapter.Dispose){try{$null=& $adapter.Dispose}catch{}}
        if($null -ne $lock){$lock.Dispose()}
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    $outcome=Invoke-DatabaseBackupRun -Mode $Mode -ConfigurationPath $ConfigurationPath -BackupDirectory $BackupDirectory -StateDirectory $StateDirectory -MinimumReserveBytes $MinimumReserveBytes
    $outcome | ConvertTo-Json -Depth 10 -Compress
    if($outcome.Status -eq 'Failed'){exit 1}
}
