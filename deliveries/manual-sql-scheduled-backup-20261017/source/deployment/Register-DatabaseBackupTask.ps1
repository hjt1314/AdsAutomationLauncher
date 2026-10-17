[CmdletBinding()]
param(
    [string]$TaskName='AdsLauncher.DatabaseBackup.EDY_DEV',
    [string]$TaskPath='\',
    [string]$ScriptPath='D:\AdsLauncherServer\scripts\Invoke-DatabaseBackup.ps1',
    [string]$StateDirectory='D:\AdsLauncherServer\data\scheduled-backup',
    [ValidateRange(1,60)][int]$StartAfterMinutes=2
)

. (Join-Path $PSScriptRoot 'Invoke-DatabaseBackup.ps1') -StateDirectory $StateDirectory

function New-DatabaseBackupTaskXml {
    param([string]$ScriptPath,[DateTimeOffset]$StartAt)
    $command=[Security.SecurityElement]::Escape((Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'))
    $arguments=[Security.SecurityElement]::Escape('-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+$ScriptPath+'" -Mode Auto')
    $working=[Security.SecurityElement]::Escape([IO.Path]::GetDirectoryName($ScriptPath))
    $boundary=$StartAt.ToString('yyyy-MM-ddTHH:mm:sszzz',[Globalization.CultureInfo]::InvariantCulture)
    return @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>EDY_DEV daily full and two-hour differential database backup.</Description></RegistrationInfo>
  <Triggers><TimeTrigger><Repetition><Interval>PT2H</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition><StartBoundary>$boundary</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>
  <Principals><Principal id="BackupSystem"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>false</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>true</Hidden><RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>
  <Actions Context="BackupSystem"><Exec><Command>$command</Command><Arguments>$arguments</Arguments><WorkingDirectory>$working</WorkingDirectory></Exec></Actions>
</Task>
"@
}

function Get-DatabaseBackupTaskSignature {
    param([string]$Xml)
    try { [xml]$document=$Xml } catch { Stop-DatabaseBackup 'InvalidTaskDefinition' }
    $namespace=[Xml.XmlNamespaceManager]::new($document.NameTable);$namespace.AddNamespace('t','http://schemas.microsoft.com/windows/2004/02/mit/task')
    function Read-TaskValue([string]$Path,[string]$Default='') {
        $node=$document.SelectSingleNode('/t:Task/'+$Path,$namespace);if($null -eq $node){return $Default};return [string]$node.InnerText
    }
    if($document.SelectNodes('/t:Task/t:Actions/*',$namespace).Count -ne 1 -or
        $document.SelectNodes('/t:Task/t:Actions/t:Exec',$namespace).Count -ne 1 -or
        $document.SelectNodes('/t:Task/t:Principals/t:Principal',$namespace).Count -ne 1 -or
        $document.SelectNodes('/t:Task/t:Triggers/*',$namespace).Count -ne 1 -or
        $document.SelectNodes('/t:Task/t:Triggers/t:TimeTrigger',$namespace).Count -ne 1) { Stop-DatabaseBackup 'TaskDefinitionConflict' }
    $start=Read-TaskValue 't:Triggers/t:TimeTrigger/t:StartBoundary'
    try{$null=[DateTimeOffset]::Parse($start,[Globalization.CultureInfo]::InvariantCulture)}catch{Stop-DatabaseBackup 'InvalidTaskDefinition'}
    $identity=Read-TaskValue 't:Principals/t:Principal/t:UserId'
    if($identity -in @('SYSTEM','NT AUTHORITY\SYSTEM')){$identity='S-1-5-18'}
    $logonType=Read-TaskValue 't:Principals/t:Principal/t:LogonType'
    # SYSTEM is inferred as TASK_LOGON_SERVICE_ACCOUNT; that enum is not an XML LogonType value.
    if($identity -eq 'S-1-5-18' -and [string]::IsNullOrWhiteSpace($logonType)){$logonType='ServiceAccount'}
    $descriptor=[ordered]@{
        Identity=$identity;LogonType=$logonType;RunLevel=(Read-TaskValue 't:Principals/t:Principal/t:RunLevel');
        Command=(Read-TaskValue 't:Actions/t:Exec/t:Command').ToLowerInvariant();Arguments=(Read-TaskValue 't:Actions/t:Exec/t:Arguments');WorkingDirectory=(Read-TaskValue 't:Actions/t:Exec/t:WorkingDirectory').ToLowerInvariant();
        Interval=(Read-TaskValue 't:Triggers/t:TimeTrigger/t:Repetition/t:Interval');Duration=(Read-TaskValue 't:Triggers/t:TimeTrigger/t:Repetition/t:Duration');
        EndBoundary=(Read-TaskValue 't:Triggers/t:TimeTrigger/t:EndBoundary');StopAtDurationEnd=(Read-TaskValue 't:Triggers/t:TimeTrigger/t:Repetition/t:StopAtDurationEnd' 'false');TriggerEnabled=(Read-TaskValue 't:Triggers/t:TimeTrigger/t:Enabled' 'true')
    }
    # CIM export omits these schema defaults; explicit non-default values still change the signature.
    $exportDefaults=@{RunOnlyIfNetworkAvailable='false';AllowStartOnDemand='true';Enabled='true';RunOnlyIfIdle='false';WakeToRun='false';Priority='7'}
    foreach($setting in @('MultipleInstancesPolicy','DisallowStartIfOnBatteries','StopIfGoingOnBatteries','AllowHardTerminate','StartWhenAvailable','RunOnlyIfNetworkAvailable','AllowStartOnDemand','Enabled','Hidden','RunOnlyIfIdle','WakeToRun','ExecutionTimeLimit','Priority')){
        $fallback=if($exportDefaults.ContainsKey($setting)){$exportDefaults[$setting]}else{''}
        $descriptor[$setting]=Read-TaskValue ('t:Settings/t:'+ $setting) $fallback
    }
    foreach($setting in @('StopOnIdleEnd','RestartOnIdle')){$descriptor['Idle'+$setting]=Read-TaskValue ('t:Settings/t:IdleSettings/t:'+$setting)}
    $sha=[Security.Cryptography.SHA256]::Create()
    try{return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($descriptor|ConvertTo-Json -Compress)))).Replace('-','').ToLowerInvariant()}finally{$sha.Dispose()}
}

function Register-DatabaseBackupSchedule {
    [CmdletBinding()]
    param(
        [string]$TaskName='AdsLauncher.DatabaseBackup.EDY_DEV',
        [string]$TaskPath='\',
        [string]$ScriptPath='D:\AdsLauncherServer\scripts\Invoke-DatabaseBackup.ps1',
        [string]$StateDirectory='D:\AdsLauncherServer\data\scheduled-backup',
        [ValidateRange(1,60)][int]$StartAfterMinutes=2,
        [DateTimeOffset]$Now=[DateTimeOffset]::Now,
        [object]$TaskAdapter=$null
    )
    $record=[ordered]@{SchemaVersion=1;RecordKind='Registration';Status='Failed';Code='Initializing';TaskName=$TaskName;TaskPath=$TaskPath;Identity='SYSTEM';Interval='PT2H';ScriptPath=$ScriptPath;ScriptSha256=$null;FirstStart=$null;DefinitionHash=$null;RecordedUtc=[DateTimeOffset]::UtcNow.ToString('o')}
    $ready=$false;$auditName='registration-'+[DateTimeOffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')+'-'+[Guid]::NewGuid().ToString('N')+'.json'
    try {
        if($TaskName -notmatch '^[A-Za-z0-9_.-]{1,120}$' -or $TaskPath -ne '\'){Stop-DatabaseBackup 'InvalidTaskIdentity'}
        $ScriptPath=Assert-DatabaseBackupPath $ScriptPath
        if(-not[IO.File]::Exists($ScriptPath) -or [IO.Path]::GetExtension($ScriptPath) -ine '.ps1' -or $ScriptPath.Contains('"') -or $ScriptPath.Contains("`n")){Stop-DatabaseBackup 'BackupScriptMissing'}
        $StateDirectory=Assert-DatabaseBackupPath $StateDirectory;[void][IO.Directory]::CreateDirectory($StateDirectory);$StateDirectory=Assert-DatabaseBackupPath $StateDirectory -ExistingDirectory;$ready=$true
        $record.ScriptPath=$ScriptPath;$record.ScriptSha256=(Get-FileHash -LiteralPath $ScriptPath -Algorithm SHA256 -ErrorAction Stop).Hash.ToLowerInvariant()
        $first=$Now.AddMinutes($StartAfterMinutes);$record.FirstStart=$first.ToString('o')
        $definition=New-DatabaseBackupTaskXml $ScriptPath $first;$record.DefinitionHash=Get-DatabaseBackupTaskSignature $definition
        if($null -eq $TaskAdapter){
            $TaskAdapter=[pscustomobject]@{
                Read={param($Name,$Path) $task=Get-ScheduledTask -TaskName $Name -TaskPath $Path -ErrorAction SilentlyContinue;if($null -eq $task){return $null};return Export-ScheduledTask -TaskName $Name -TaskPath $Path -ErrorAction Stop}
                Register={param($Name,$Path,$Xml) $null=Register-ScheduledTask -TaskName $Name -TaskPath $Path -Xml $Xml -ErrorAction Stop}
            }
        }
        $existing=& $TaskAdapter.Read $TaskName $TaskPath
        if(-not[string]::IsNullOrWhiteSpace([string]$existing)){
            if((Get-DatabaseBackupTaskSignature ([string]$existing)) -cne $record.DefinitionHash){Stop-DatabaseBackup 'TaskDefinitionConflict'}
            $record.Status='AlreadyExists';$record.Code='Unchanged'
            [xml]$old=$existing;$record.FirstStart=[string]$old.Task.Triggers.TimeTrigger.StartBoundary
        }else{
            $null=& $TaskAdapter.Register $TaskName $TaskPath $definition
            $saved=& $TaskAdapter.Read $TaskName $TaskPath
            if([string]::IsNullOrWhiteSpace([string]$saved) -or (Get-DatabaseBackupTaskSignature ([string]$saved)) -cne $record.DefinitionHash){Stop-DatabaseBackup 'TaskReadbackMismatch'}
            $record.Status='Registered';$record.Code='Created'
        }
        Write-DatabaseBackupRecord $StateDirectory $auditName $record
        return [pscustomobject]$record
    }catch{
        $failure=$_.Exception;while($failure.InnerException -and -not $failure.Data.Contains('DatabaseBackupCode')){$failure=$failure.InnerException}
        $record.Code=if($failure.Data.Contains('DatabaseBackupCode')){[string]$failure.Data['DatabaseBackupCode']}else{'RegistrationFailed'};$record.Status='Failed'
        if($ready){try{Write-DatabaseBackupRecord $StateDirectory $auditName $record}catch{$record.Code='StateUnavailable'}}
        return [pscustomobject]$record
    }
}

if($MyInvocation.InvocationName -ne '.'){
    $outcome=Register-DatabaseBackupSchedule -TaskName $TaskName -TaskPath $TaskPath -ScriptPath $ScriptPath -StateDirectory $StateDirectory -StartAfterMinutes $StartAfterMinutes
    $outcome|ConvertTo-Json -Depth 8 -Compress
    if($outcome.Status -eq 'Failed'){exit 1}
}
