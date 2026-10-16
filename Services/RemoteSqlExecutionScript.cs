namespace AdsAutomationLauncher.Services;

/// <summary>
/// 服务器端 SQL Server 执行器：连接串仅在服务器读取，执行前留痕并按文件停止于首个失败。
/// 文件备份不代表数据库回滚；已认领请求不会重放，未知结果必须显式核查。
/// </summary>
internal static class RemoteSqlExecutionScript
{
    internal const string Content = """
param(
    [Parameter(Mandatory=$true)][ValidateSet('Preflight','Execute','Query','Acknowledge')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$RequestPath
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version 2
$script:record = $null
$script:request = $null
$script:ownsClaim = $false
$script:sqlMayHaveRun = $false
$script:configurationGate = $null
$script:failureCode = 'InvalidRequest'
$script:messages = @{
    Ready='服务器配置、sqlcmd 和只读连接检查通过。'
    Running='服务器正在执行本次 SQL 文件。'
    Succeeded='本次 SQL 文件全部执行完成。'
    Failed='SQL 执行未完成；已成功的脚本不自动回滚，后续文件未执行。'
    Pending='数据库执行结果待确认，请核查原任务，勿重复执行。'
    Acknowledged='已确认本次任务不再运行并解除阻断；不会重新执行原请求。'
    InvalidRequest='执行请求或路径无效，请重新检查服务器目录。'
    UnsafePath='路径包含链接、特殊名称或越界内容。'
    ConfigurationProtected='服务器配置不能位于上传目标、上传批次或执行目录内。'
    ConfigurationUnreadable='无法读取服务器 sql-runner.json，请检查路径和服务器账号权限。'
    ConfigurationInvalid='服务器执行配置格式或字段无效。'
    ConfigurationChanged='服务器执行配置已变化，请重新预检后创建新任务。'
    ConnectionOptionsUnsupported='服务器连接串含当前执行器不能明确映射的参数。'
    DatabaseRequired='服务器连接串必须明确指定 SQL Server 实例和数据库。'
    SqlCmdUnavailable='服务器 sqlcmd 无法运行，请检查完整路径及执行权限。'
    SqlCmdUnsupported='仅支持已安装的 Microsoft ODBC sqlcmd 15 或更新版本。'
    EncryptionUnsupported='当前 sqlcmd 无法明确表达服务器配置要求的加密方式。'
    ConnectionFailed='服务器数据库只读连接检查失败，请在服务器核查身份、网络及证书。'
    SourceMismatch='本次 SQL 文件或上传清单与预览校验值不一致。'
    EncodingInvalid='SQL 文件编码无效，请在服务器配置正确的 InputCodePage。'
    SqlCmdDirectiveUnsupported='仅支持纯 T-SQL 和 GO；SQLCMD 元命令不能作为执行输入。'
    ConfigurationBusy='同一服务器配置已有任务执行中，请等待原任务结束。'
    PreviousExecutionPending='同一服务器配置存在未核查任务，请先查询并核查原任务。'
    StateUnavailable='执行记录无法可靠保存或读取，已停止继续执行；请核查原任务。'
    ProcessStillRunning='原任务或 SQL 子进程仍在运行，不能解除限制。'
    ProcessIdentityUnknown='SQL 进程身份未完整保存，请由服务器管理员核查，不能自动解除。'
    ExecutionTimedOut='SQL 执行或结果读取超时，数据库结果待确认，后续文件未执行。'
    SqlFailed='SQL 返回失败，已停止后续文件；不自动回滚已提交的数据。'
    Unexpected='服务器执行过程异常，详细原因请由服务器管理员核查。'
}
function Fail([string]$code) { throw [InvalidOperationException]::new($code) }
function Get-Value($value,[string]$name,$fallback=$null) {
    if ($null -eq $value) { return $fallback }
    $property = $value.PSObject.Properties[$name]
    if ($null -eq $property) { return $fallback }
    return $property.Value
}
function Full-Path([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path) -or $path -notmatch '^[A-Za-z]:[\\/]' -or $path.StartsWith('\\')) { Fail 'UnsafePath' }
    foreach ($part in $path.Substring(3).TrimEnd('\','/').Replace('\','/').Split('/')) {
        if (!$part -or $part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
            $part -match '^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)') { Fail 'UnsafePath' }
    }
    return [IO.Path]::GetFullPath($path).TrimEnd('\','/')
}
function Assert-SafePath([string]$path) {
    $cursor = $path
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if (((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail 'UnsafePath' }
        }
        $next = [IO.Path]::GetDirectoryName($cursor)
        if ($next -eq $cursor) { break }
        $cursor = $next
    }
}
function Is-Inside([string]$path,[string]$root) {
    return $path.Equals($root,[StringComparison]::OrdinalIgnoreCase) -or
        $path.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)
}
function Relative-Path([string]$root,[string]$relative) {
    if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative)) { Fail 'UnsafePath' }
    $full = Full-Path ([IO.Path]::Combine($root,$relative.Replace('/','\')))
    if (!(Is-Inside $full $root) -or $full.Equals($root,[StringComparison]::OrdinalIgnoreCase)) { Fail 'UnsafePath' }
    Assert-SafePath $full
    return $full
}
function Hash-Bytes([byte[]]$bytes) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','') }
    finally { $hash.Dispose() }
}
function Hash-File([string]$path) {
    Assert-SafePath $path
    $stream = [IO.File]::Open($path,'Open','Read','Read')
    $hash = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') }
    finally { $hash.Dispose(); $stream.Dispose() }
}
function Write-NewJson([string]$path,$value) {
    Assert-SafePath $path
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $value -Depth 12 -Compress))
    $stream = [IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Write-AtomicJson([string]$path,$value) {
    try {
        $parent = [IO.Path]::GetDirectoryName($path)
        Assert-SafePath $parent
        [IO.Directory]::CreateDirectory($parent) | Out-Null
        $revision = [guid]::NewGuid().ToString('N')
        $pending = $path+'.pending-'+$revision
        Write-NewJson $pending $value
        if ([IO.File]::Exists($path)) {
            for ($attempt=0; ; $attempt++) {
                try { [IO.File]::Replace($pending,$path,$path+'.backup-'+$revision); break }
                catch {
                    $failure=$_.Exception
                    while ($null -ne $failure.InnerException) { $failure=$failure.InnerException }
                    # SFTP 进度读取可能短暂占用状态文件；仅重试同一替换，不重写文件或重跑 SQL。
                    if ($attempt -ge 19 -or $failure -isnot [IO.IOException] -or ($failure.HResult -band 65535) -notin @(32,33)) { throw }
                    Start-Sleep -Milliseconds 100
                }
            }
        }
        else { [IO.File]::Move($pending,$path) }
    } catch { Fail 'StateUnavailable' }
}
function New-FileStates {
    $items = New-Object 'System.Collections.Generic.List[object]'
    foreach ($file in @(Get-Value $script:request 'Files' @())) {
        $items.Add([pscustomobject]@{ RelativePath=[string](Get-Value $file 'RelativePath' ''); State='NotStarted'; Message='尚未执行。'; ExitCode=$null })
    }
    return ,$items.ToArray()
}
function Request-Fingerprint {
    $files=@(Get-Value $script:request 'Files' @() | ForEach-Object {
        [ordered]@{RelativePath=[string]$_.RelativePath;Sha256=[string]$_.Sha256}
    })
    $identity=[ordered]@{
        ConfigurationPath=[string](Get-Value $script:request 'ConfigurationPath' '')
        RemoteDirectory=[string](Get-Value $script:request 'RemoteDirectory' '')
        UploadRunDirectory=[string](Get-Value $script:request 'UploadRunDirectory' '')
        ExpectedConfigurationHash=[string](Get-Value $script:request 'ExpectedConfigurationHash' '')
        Files=$files
    }
    return Hash-Bytes ([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $identity -Depth 8 -Compress)))
}
function New-State([string]$state,[string]$code='') {
    if (!$code) { $code=$state }
    return [pscustomobject][ordered]@{
        State=$state; Success=($state -in @('Ready','Succeeded')); Pending=($state -in @('Running','Pending'))
        ErrorCode=$code; Message=$script:messages[$code]
        RequestId=[string](Get-Value $script:request 'RequestId' '')
        RemoteRunDirectory=[string](Get-Value $script:request 'ExecutionDirectory' '')
        ConfigurationHash=''; ConfigurationStateDirectory=''; RequestFingerprint=(Request-Fingerprint)
        WorkerPid=$PID; WorkerCreatedUtcTicks=[Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
        SqlCmdPid=0; SqlCmdCreatedUtcTicks=0L; LaunchIdentityIncomplete=$false
        UpdatedUtc=[DateTime]::UtcNow.ToString('o'); Files=(New-FileStates)
    }
}
function Set-RecordState([string]$state,[string]$code='') {
    if (!$code) { $code=$state }
    $script:record.State=$state
    $script:record.Success=($state -in @('Ready','Succeeded'))
    $script:record.Pending=($state -in @('Running','Pending'))
    $script:record.ErrorCode=$code
    $script:record.Message=$script:messages[$code]
    $script:record.UpdatedUtc=[DateTime]::UtcNow.ToString('o')
}
function Normalize-RecordFlags($value) {
    if ($null -eq $value) { return }
    if ($value -is [Collections.IDictionary]) {
        $state=[string]$value['State']
        $value['Success']=($state -in @('Ready','Succeeded'))
        $value['Pending']=($state -in @('Running','Pending'))
    } else {
        $state=[string](Get-Value $value 'State' '')
        Add-Member -InputObject $value -MemberType NoteProperty -Name Success -Value ($state -in @('Ready','Succeeded')) -Force
        Add-Member -InputObject $value -MemberType NoteProperty -Name Pending -Value ($state -in @('Running','Pending')) -Force
    }
}
function Save-Record {
    # 两条执行入口共用落盘函数，先归一标志，避免状态已成功而旧布尔值仍表示失败。
    Normalize-RecordFlags $script:record
    $script:record.UpdatedUtc=[DateTime]::UtcNow.ToString('o')
    Write-AtomicJson (Join-Path $script:request.ExecutionDirectory 'status.json') $script:record
}
function Same-Process([int]$processId,[long]$ticks) {
    if ($processId -le 0 -or $ticks -le 0) { return $false }
    $process=$null
    try { $process=[Diagnostics.Process]::GetProcessById($processId); return $process.StartTime.ToUniversalTime().Ticks -eq $ticks }
    catch [ArgumentException] { return $false }
    catch { Fail 'ProcessIdentityUnknown' }
    finally { if ($null -ne $process) { $process.Dispose() } }
}
function Read-RunState {
    $path = Join-Path $script:request.ExecutionDirectory 'status.json'
    if (![IO.File]::Exists($path)) { return (New-State 'Pending' 'StateUnavailable') }
    try {
        Assert-SafePath $path
        $state = [IO.File]::ReadAllText($path,[Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($state.RequestId -cne $script:request.RequestId -or
            $state.RemoteRunDirectory -ine $script:request.ExecutionDirectory -or
            [string](Get-Value $state 'RequestFingerprint' '') -cne (Request-Fingerprint)) { Fail 'StateUnavailable' }
        $expected=@(Get-Value $script:request 'Files' @())
        if (@($state.Files).Count -ne $expected.Count) { Fail 'StateUnavailable' }
        for ($i=0;$i -lt $expected.Count;$i++) {
            if ($state.Files[$i].RelativePath -cne $expected[$i].RelativePath) { Fail 'StateUnavailable' }
        }
        if ($state.State -eq 'Running') {
            if (!(Same-Process ([int]$state.WorkerPid) ([long]$state.WorkerCreatedUtcTicks))) {
                $state.State='Pending'; $state.Success=$false; $state.Pending=$true
                $state.ErrorCode='Pending'; $state.Message=$script:messages.Pending
            }
        }
        return $state
    } catch { return (New-State 'Pending' 'StateUnavailable') }
}
function Check-Request {
    $script:request.RequestId=[string]$script:request.RequestId
    $id=[guid]::Empty
    if (![guid]::TryParse($script:request.RequestId,[ref]$id)) { Fail 'InvalidRequest' }
    $script:request.ExecutionDirectory=Full-Path ([string]$script:request.ExecutionDirectory)
    Assert-SafePath $script:request.ExecutionDirectory
    $directoryId=[guid]::Empty
    if (![guid]::TryParse([IO.Path]::GetFileName($script:request.ExecutionDirectory),[ref]$directoryId) -or $directoryId -ne $id) { Fail 'InvalidRequest' }
    if ($Mode -in @('Query','Acknowledge')) { return }
    $script:request.ConfigurationPath=Full-Path ([string]$script:request.ConfigurationPath)
    $script:request.RemoteDirectory=Full-Path ([string]$script:request.RemoteDirectory)
    Assert-SafePath $script:request.ConfigurationPath
    Assert-SafePath $script:request.RemoteDirectory
    $stage=Join-Path ([IO.Path]::GetDirectoryName($script:request.RemoteDirectory)) ('.'+[IO.Path]::GetFileName($script:request.RemoteDirectory)+'.ads-sql-execution')
    $uploadStage=Join-Path ([IO.Path]::GetDirectoryName($script:request.RemoteDirectory)) ('.'+[IO.Path]::GetFileName($script:request.RemoteDirectory)+'.ads-publish')
    if ([IO.Path]::GetDirectoryName($script:request.ExecutionDirectory) -ine $stage) { Fail 'InvalidRequest' }
    if ((Is-Inside $script:request.ConfigurationPath $script:request.RemoteDirectory) -or
        (Is-Inside $script:request.ConfigurationPath $stage) -or
        (Is-Inside $script:request.ConfigurationPath $uploadStage)) { Fail 'ConfigurationProtected' }
    if ($Mode -eq 'Execute') {
        $script:request.UploadRunDirectory=Full-Path ([string]$script:request.UploadRunDirectory)
        Assert-SafePath $script:request.UploadRunDirectory
        $uploadStage=Join-Path ([IO.Path]::GetDirectoryName($script:request.RemoteDirectory)) ('.'+[IO.Path]::GetFileName($script:request.RemoteDirectory)+'.ads-publish')
        if ([IO.Path]::GetDirectoryName($script:request.UploadRunDirectory) -ine $uploadStage) { Fail 'InvalidRequest' }
        if (Is-Inside $script:request.ConfigurationPath $uploadStage) { Fail 'ConfigurationProtected' }
    }
}
function Read-Configuration {
    $script:failureCode='ConfigurationUnreadable'
    $bytes=[IO.File]::ReadAllBytes($script:request.ConfigurationPath)
    $hash=Hash-Bytes $bytes
    if ($Mode -eq 'Execute' -and $hash -ine [string](Get-Value $script:request 'ExpectedConfigurationHash' '')) { Fail 'ConfigurationChanged' }
    $script:failureCode='ConfigurationInvalid'
    $config=[Text.UTF8Encoding]::new($false,$true).GetString($bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
    $allowed=@('ConnectionString','SqlCmdPath','InputCodePage','QueryTimeoutSeconds')
    foreach ($property in $config.PSObject.Properties) { if ($property.Name -cnotin $allowed) { Fail 'ConfigurationInvalid' } }
    $sqlcmd=Full-Path ([string](Get-Value $config 'SqlCmdPath' ''))
    Assert-SafePath $sqlcmd
    if (![IO.File]::Exists($sqlcmd) -or [IO.Path]::GetFileName($sqlcmd) -ine 'sqlcmd.exe') { Fail 'SqlCmdUnavailable' }
    $targetParent=[IO.Path]::GetDirectoryName($script:request.RemoteDirectory)
    $targetName=[IO.Path]::GetFileName($script:request.RemoteDirectory)
    if ((Is-Inside $sqlcmd $script:request.RemoteDirectory) -or
        (Is-Inside $sqlcmd (Join-Path $targetParent ('.'+$targetName+'.ads-publish'))) -or
        (Is-Inside $sqlcmd (Join-Path $targetParent ('.'+$targetName+'.ads-sql-execution')))) { Fail 'ConfigurationProtected' }
    Add-Type -AssemblyName System.Data
    $connection=[System.Data.SqlClient.SqlConnectionStringBuilder]::new([string](Get-Value $config 'ConnectionString' ''))
    $supported=@('Data Source','Initial Catalog','Integrated Security','User ID','Password','Encrypt','TrustServerCertificate','Connect Timeout')
    foreach ($key in $connection.Keys) {
        if ($connection.ShouldSerialize($key) -and $key -notin $supported) { Fail 'ConnectionOptionsUnsupported' }
    }
    if ([string]::IsNullOrWhiteSpace($connection.DataSource) -or [string]::IsNullOrWhiteSpace($connection.InitialCatalog)) { Fail 'DatabaseRequired' }
    if ($connection.ConnectTimeout -lt 1 -or $connection.ConnectTimeout -gt 300) { Fail 'ConfigurationInvalid' }
    if ($connection.IntegratedSecurity) {
        if ($connection.ShouldSerialize('User ID') -or $connection.ShouldSerialize('Password')) { Fail 'ConnectionOptionsUnsupported' }
    } elseif ([string]::IsNullOrWhiteSpace($connection.UserID) -or [string]::IsNullOrEmpty($connection.Password)) { Fail 'ConfigurationInvalid' }
    $codePage=[int](Get-Value $config 'InputCodePage' 65001)
    $timeout=[int](Get-Value $config 'QueryTimeoutSeconds' 300)
    if ($timeout -lt 1 -or $timeout -gt 86400) { Fail 'ConfigurationInvalid' }
    $encoding=[Text.Encoding]::GetEncoding($codePage,[Text.EncoderFallback]::ExceptionFallback,[Text.DecoderFallback]::ExceptionFallback)
    $pathHash=Hash-Bytes ([Text.Encoding]::UTF8.GetBytes($script:request.ConfigurationPath.ToUpperInvariant()))
    $stateDirectory=Join-Path ([IO.Path]::GetDirectoryName($script:request.ConfigurationPath)) ('.sql-runner-state-'+$pathHash.Substring(0,16))
    Assert-SafePath $stateDirectory
    return [pscustomobject]@{ Hash=$hash; SqlCmd=$sqlcmd; Connection=$connection; InputEncoding=$encoding; QueryTimeout=$timeout; StateDirectory=$stateDirectory; Arguments=@() }
}
function Initialize-ProcessRunner {
    if ('AdsLauncherSql.SafeProcess' -as [type]) { return }
    $code=@'
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
namespace AdsLauncherSql {
    public sealed class ProcessResult {
        public int ExitCode; public bool TimedOut; public string Output; public int Pid; public long StartedTicks;
    }
    public static class SafeProcess {
        static string ReadBounded(StreamReader reader, bool capture) {
            char[] buffer=new char[4096]; StringBuilder output=new StringBuilder(); int count;
            while ((count=reader.Read(buffer,0,buffer.Length))>0) {
                if (capture && output.Length<65536) output.Append(buffer,0,Math.Min(count,65536-output.Length));
            }
            return output.ToString();
        }
        public static string Quote(string value) {
            bool needsQuotes=value.Length==0;
            foreach(char c in value) if(char.IsWhiteSpace(c)||c=='"') { needsQuotes=true; break; }
            // sqlcmd 会自行解析开关；只有空参数或含空白、引号的值才需要 Windows 引用。
            if(!needsQuotes) return value;
            StringBuilder output=new StringBuilder("\""); int slashes=0;
            foreach(char c in value) {
                if(c=='\\') { slashes++; continue; }
                if(c=='"') { output.Append('\\',slashes*2+1); output.Append(c); slashes=0; continue; }
                output.Append('\\',slashes); slashes=0; output.Append(c);
            }
            output.Append('\\',slashes*2); output.Append('"'); return output.ToString();
        }
        public static ProcessResult Run(string executable,string[] arguments,string password,string directory,int seconds,bool capture,Action<int,long> started) {
            ProcessStartInfo info=new ProcessStartInfo(); info.FileName=executable; info.WorkingDirectory=directory;
            StringBuilder command=new StringBuilder();
            foreach(string value in arguments) { if(command.Length>0)command.Append(' '); command.Append(Quote(value)); }
            info.Arguments=command.ToString(); info.UseShellExecute=false; info.CreateNoWindow=true;
            info.RedirectStandardOutput=true; info.RedirectStandardError=true; info.RedirectStandardInput=true;
            string[] keys=new string[info.EnvironmentVariables.Count]; info.EnvironmentVariables.Keys.CopyTo(keys,0);
            foreach(string key in keys) if(key.StartsWith("SQLCMD",StringComparison.OrdinalIgnoreCase)||key.StartsWith("OSQL",StringComparison.OrdinalIgnoreCase)) info.EnvironmentVariables.Remove(key);
            if(password!=null) info.EnvironmentVariables["SQLCMDPASSWORD"]=password;
            using(Process process=new Process()) {
                process.StartInfo=info; bool didStart=false;
                try {
                    if(!process.Start()) throw new InvalidOperationException(); didStart=true;
                    process.StandardInput.Close();
                    var output=Task.Factory.StartNew(()=>ReadBounded(process.StandardOutput,capture));
                    var error=Task.Factory.StartNew(()=>ReadBounded(process.StandardError,capture));
                    ProcessResult result=new ProcessResult(); result.Pid=process.Id; result.StartedTicks=process.StartTime.ToUniversalTime().Ticks;
                    if(started!=null) started(result.Pid,result.StartedTicks);
                    if(!process.WaitForExit(seconds*1000)) { result.TimedOut=true; try {process.Kill();}catch{} process.WaitForExit(5000); }
                    if(!Task.WaitAll(new Task[]{output,error},5000)) result.TimedOut=true;
                    result.ExitCode=process.HasExited?process.ExitCode:-1;
                    result.Output=capture && !result.TimedOut?output.Result+error.Result:"";
                    return result;
                } catch { if(didStart)try{if(!process.HasExited)process.Kill();}catch{} throw; }
                finally { info.EnvironmentVariables.Remove("SQLCMDPASSWORD"); }
            }
        }
    }
}
'@
    Add-Type -TypeDefinition $code -Language CSharp
}
function Test-SqlEnvironment($context) {
    Initialize-ProcessRunner
    $script:failureCode='SqlCmdUnavailable'
    $help=[AdsLauncherSql.SafeProcess]::Run($context.SqlCmd,[string[]]@('-?'),$null,[IO.Path]::GetDirectoryName($context.SqlCmd),20,$true,$null)
    if ($help.TimedOut -or $help.ExitCode -ne 0) { Fail 'SqlCmdUnavailable' }
    # 本地化或 GBK 解码可能改变说明文字；版本必须紧随 ASCII 产品标识，不能误取版权或参数中的数字。
    $version=[regex]::Match($help.Output,'(?im)^[ \t]*Microsoft[ \t]*\(R\)[ \t]*SQL[ \t]+Server\b[^\r\n]*\r?\n[^\r\n]*?[ \t]+(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?[ \t]+NT[ \t]*\r?$')
    if (!$version.Success -or [int]$version.Groups[1].Value -lt 15) { Fail 'SqlCmdUnsupported' }
    $modernEncryption=$help.Output -match '-N\s*\[\s*s\s*\|\s*m\s*\|\s*o\s*\]'
    $arguments=New-Object 'System.Collections.Generic.List[string]'
    foreach ($value in @('-S',$context.Connection.DataSource,'-d',$context.Connection.InitialCatalog,'-b','-x','-r','1','-f','i:65001,o:65001','-l',[string]$context.Connection.ConnectTimeout)) { $arguments.Add($value) }
    if ($context.Connection.IntegratedSecurity) { $arguments.Add('-E') }
    else { $arguments.Add('-U'); $arguments.Add($context.Connection.UserID) }
    if ($context.Connection.Encrypt) { $arguments.Add($(if($modernEncryption){'-Nm'}else{'-N'})) }
    elseif ($modernEncryption) { $arguments.Add('-No') }
    else { Fail 'EncryptionUnsupported' }
    if ($context.Connection.TrustServerCertificate) { $arguments.Add('-C') }
    $context.Arguments=$arguments.ToArray()
    $password=$null
    if (!$context.Connection.IntegratedSecurity) { $password=$context.Connection.Password }
    $script:failureCode='ConnectionFailed'
    $check=[AdsLauncherSql.SafeProcess]::Run($context.SqlCmd,[string[]]($context.Arguments+@('-t','30','-Q','SET NOCOUNT ON; SELECT 1;')),$password,[IO.Path]::GetDirectoryName($context.SqlCmd),($context.Connection.ConnectTimeout+40),$false,$null)
    if ($check.TimedOut -or $check.ExitCode -ne 0) { Fail 'ConnectionFailed' }
}
function Lock-Configuration([string]$directory) {
    Assert-SafePath $directory
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    try { return [IO.File]::Open((Join-Path $directory 'execution.lock'),'OpenOrCreate','ReadWrite','None') }
    catch { Fail 'ConfigurationBusy' }
}
function Assert-PreviousCompleted([string]$directory) {
    $activePath=Join-Path $directory 'active.json'
    if (![IO.File]::Exists($activePath)) { return }
    try {
        Assert-SafePath $activePath
        $active=[IO.File]::ReadAllText($activePath,[Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($active.RequestId -ceq $script:request.RequestId) { return }
        $previousPath=Join-Path (Full-Path $active.ExecutionDirectory) 'status.json'
        Assert-SafePath $previousPath
        $previous=[IO.File]::ReadAllText($previousPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($previous.RequestId -cne $active.RequestId -or $previous.State -notin @('Succeeded','Failed','Acknowledged')) { Fail 'PreviousExecutionPending' }
    } catch { Fail 'PreviousExecutionPending' }
}
function Prepare-SqlFiles($context) {
    $script:failureCode='SourceMismatch'
    $uploadRequestPath=Join-Path $script:request.UploadRunDirectory 'request.json'
    Assert-SafePath $uploadRequestPath
    $upload=[IO.File]::ReadAllText($uploadRequestPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
    if ((Full-Path $upload.RemoteDirectory) -ine $script:request.RemoteDirectory -or [bool]$upload.Backend) { Fail 'SourceMismatch' }
    $uploadStatusPath=Join-Path $script:request.UploadRunDirectory 'status.json'
    Assert-SafePath $uploadStatusPath
    $uploadStatus=[IO.File]::ReadAllText($uploadStatusPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
    if ($uploadStatus.State -ne 'Succeeded') { Fail 'SourceMismatch' }
    $payload=Join-Path $script:request.UploadRunDirectory 'payload'
    $inputs=Join-Path $script:request.ExecutionDirectory 'inputs'
    if ([IO.Directory]::Exists($inputs) -or [IO.File]::Exists($inputs)) { Fail 'SourceMismatch' }
    [IO.Directory]::CreateDirectory($inputs) | Out-Null
    $files=@(Get-Value $script:request 'Files' @())
    if (!$files.Count) { Fail 'SourceMismatch' }
    $seen=New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $manifest=@{}
    foreach ($item in @($upload.Files)) { if ($manifest.ContainsKey([string]$item.Path)) { Fail 'SourceMismatch' }; $manifest[[string]$item.Path]=$item }
    $prepared=New-Object 'System.Collections.Generic.List[string]'
    for ($i=0;$i -lt $files.Count;$i++) {
        $file=$files[$i]; $relative=[string]$file.RelativePath
        if (!$relative.EndsWith('.sql',[StringComparison]::OrdinalIgnoreCase) -or !$seen.Add($relative.Replace('\','/')) -or
            [string]$file.Sha256 -notmatch '^[A-Fa-f0-9]{64}$' -or !$manifest.ContainsKey($relative) -or
            $manifest[$relative].Hash -ine $file.Sha256) { Fail 'SourceMismatch' }
        $source=Relative-Path $payload $relative
        $script:failureCode='SourceMismatch'
        $stream=[IO.File]::Open($source,'Open','Read','Read')
        try {
            if ($stream.Length -ne [long]$manifest[$relative].Size -or $stream.Length -gt 268435456) { Fail 'SourceMismatch' }
            $memory=[IO.MemoryStream]::new()
            try { $stream.CopyTo($memory); $bytes=$memory.ToArray() } finally { $memory.Dispose() }
            if ((Hash-Bytes $bytes) -ine $file.Sha256) { Fail 'SourceMismatch' }
        } finally { $stream.Dispose() }
        $script:failureCode='EncodingInvalid'
        $encoding=$context.InputEncoding; $offset=0
        if ($bytes.Length -ge 4 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254 -and $bytes[2] -eq 0 -and $bytes[3] -eq 0) { $encoding=[Text.UTF32Encoding]::new($false,$true,$true); $offset=4 }
        elseif ($bytes.Length -ge 4 -and $bytes[0] -eq 0 -and $bytes[1] -eq 0 -and $bytes[2] -eq 254 -and $bytes[3] -eq 255) { $encoding=[Text.UTF32Encoding]::new($true,$true,$true); $offset=4 }
        elseif ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { $encoding=[Text.UTF8Encoding]::new($false,$true); $offset=3 }
        elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254) { $encoding=[Text.UnicodeEncoding]::new($false,$true,$true); $offset=2 }
        elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 254 -and $bytes[1] -eq 255) { $encoding=[Text.UnicodeEncoding]::new($true,$true,$true); $offset=2 }
        $text=$encoding.GetString($bytes,$offset,$bytes.Length-$offset)
        if ($text.IndexOf([char]0) -ge 0) { Fail 'EncodingInvalid' }
        # 禁止用户 SQLCMD 元命令，避免换连接、引用文件重复执行、输出重定向或调用操作系统；GO 原样交给 sqlcmd。
        if ([regex]::IsMatch($text,'(?im)^\s*(?::|!!|(?:ED|QUIT|EXIT|RESET)(?:\s|\(|$))')) { Fail 'SqlCmdDirectiveUnsupported' }
        $destination=Join-Path $inputs ($i.ToString('D6')+'.sql')
        $encoded=[Text.UTF8Encoding]::new($false,$true).GetBytes($text)
        $output=[IO.File]::Open($destination,'CreateNew','Write','None')
        try { $output.Write($encoded,0,$encoded.Length); $output.Flush($true) } finally { $output.Dispose() }
        $prepared.Add($destination)
    }
    return ,$prepared.ToArray()
}
try {
    $RequestPath=Full-Path $RequestPath
    Assert-SafePath $RequestPath
    $script:request=[IO.File]::ReadAllText($RequestPath,[Text.Encoding]::UTF8) | ConvertFrom-Json
    Check-Request
    if ($Mode -eq 'Query') { $script:record=Read-RunState }
    elseif ($Mode -eq 'Acknowledge') {
        $script:record=Read-RunState
        if ($script:record.State -in @('Succeeded','Failed','Acknowledged')) { }
        else {
            if (!$script:record.ConfigurationStateDirectory) { Fail 'StateUnavailable' }
            $stateDirectory=Full-Path $script:record.ConfigurationStateDirectory
            $script:configurationGate=Lock-Configuration $stateDirectory
            if ((Same-Process ([int]$script:record.WorkerPid) ([long]$script:record.WorkerCreatedUtcTicks)) -or
                (Same-Process ([int]$script:record.SqlCmdPid) ([long]$script:record.SqlCmdCreatedUtcTicks))) { Fail 'ProcessStillRunning' }
            if ($script:record.LaunchIdentityIncomplete) { Fail 'ProcessIdentityUnknown' }
            Set-RecordState 'Acknowledged'
            Save-Record
        }
    }
    elseif ($Mode -eq 'Preflight') {
        $context=Read-Configuration
        $script:configurationGate=Lock-Configuration $context.StateDirectory
        Assert-PreviousCompleted $context.StateDirectory
        Test-SqlEnvironment $context
        if ((Hash-File $script:request.ConfigurationPath) -ine $context.Hash) { Fail 'ConfigurationChanged' }
        $script:record=New-State 'Ready'
        $script:record.ConfigurationHash=$context.Hash
    }
    else {
        [IO.Directory]::CreateDirectory($script:request.ExecutionDirectory) | Out-Null
        $claim=Join-Path $script:request.ExecutionDirectory 'claim.json'
        try { Write-NewJson $claim ([ordered]@{RequestId=$script:request.RequestId; CreatedUtc=[DateTime]::UtcNow.ToString('o')}); $script:ownsClaim=$true }
        catch {
            if ([IO.File]::Exists($claim)) { $script:record=Read-RunState }
            else { Fail 'StateUnavailable' }
        }
        if ($script:ownsClaim) {
            $script:record=New-State 'Running'
            Save-Record
            $context=Read-Configuration
            $script:record.ConfigurationHash=$context.Hash
            $script:record.ConfigurationStateDirectory=$context.StateDirectory
            Save-Record
            $script:configurationGate=Lock-Configuration $context.StateDirectory
            Assert-PreviousCompleted $context.StateDirectory
            Write-AtomicJson (Join-Path $context.StateDirectory 'active.json') ([ordered]@{RequestId=$script:request.RequestId; ExecutionDirectory=$script:request.ExecutionDirectory})
            $prepared=Prepare-SqlFiles $context
            Test-SqlEnvironment $context
            for ($i=0;$i -lt $prepared.Count;$i++) {
                if ((Hash-File $script:request.ConfigurationPath) -ine $context.Hash) { Fail 'ConfigurationChanged' }
                $script:record.Files[$i].State='Running'; $script:record.Files[$i].Message='正在执行。'
                $script:record.SqlCmdPid=0; $script:record.SqlCmdCreatedUtcTicks=0L
                $script:record.LaunchIdentityIncomplete=$true
                Save-Record
                $password=$null
                if (!$context.Connection.IntegratedSecurity) { $password=$context.Connection.Password }
                $started=[Action[int,long]]{
                    param($childId,$childTicks)
                    $script:record.SqlCmdPid=$childId; $script:record.SqlCmdCreatedUtcTicks=$childTicks
                    $script:record.LaunchIdentityIncomplete=$false
                    Save-Record
                }
                $script:failureCode='Unexpected'
                $script:sqlMayHaveRun=$true
                $result=[AdsLauncherSql.SafeProcess]::Run($context.SqlCmd,[string[]]($context.Arguments+@('-t',[string]$context.QueryTimeout,'-i',$prepared[$i])),$password,[IO.Path]::GetDirectoryName($prepared[$i]),($context.Connection.ConnectTimeout+$context.QueryTimeout+15),$false,$started)
                if ($result.TimedOut) { Set-RecordState 'Pending' 'ExecutionTimedOut'; Save-Record; break }
                $script:record.Files[$i].ExitCode=$result.ExitCode
                if ($result.ExitCode -ne 0) {
                    $script:record.Files[$i].State='Failed'; $script:record.Files[$i].Message=$script:messages.SqlFailed
                    Set-RecordState 'Failed' 'SqlFailed'; Save-Record; break
                }
                $script:record.Files[$i].State='Succeeded'; $script:record.Files[$i].Message='执行完成。'
                Save-Record
                $script:sqlMayHaveRun=$false
            }
            if ($script:record.State -eq 'Running') { Set-RecordState 'Succeeded'; Save-Record }
        }
    }
} catch {
    $code=$_.Exception.Message
    if (!$script:messages.ContainsKey($code)) { $code=$script:failureCode }
    if (!$script:messages.ContainsKey($code)) { $code='Unexpected' }
    if ($null -eq $script:record) { $script:record=New-State 'Failed' $code }
    if ($Mode -in @('Query','Acknowledge')) {
        Set-RecordState 'Pending' $code
    } elseif ($script:sqlMayHaveRun -or $code -eq 'StateUnavailable') {
        Set-RecordState 'Pending' $code
        if ($script:ownsClaim) { try { Save-Record } catch { } }
    } else {
        Set-RecordState 'Failed' $code
        if ($script:ownsClaim) { try { Save-Record } catch { Set-RecordState 'Pending' 'StateUnavailable' } }
    }
} finally {
    if ($null -ne $script:configurationGate) { $script:configurationGate.Dispose() }
}
if ($null -eq $script:record) { $script:record=New-State 'Pending' 'Unexpected' }
Normalize-RecordFlags $script:record
# 原始 sqlcmd 输出始终在服务器进程中排空并丢弃；只返回固定脱敏文案和逐文件状态。
ConvertTo-Json -InputObject $script:record -Depth 12 -Compress

""";
}
