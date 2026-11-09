using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>启动器存活期间定期采样指定服务器；证据不足时只记录，不结束进程。</summary>
public sealed class RemoteSshSelfCheckManager : IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, Observation> _previous = new();
    private readonly Queue<string> _history = new();
    private readonly object _gate = new();
    private int _busy;
    private bool _enabled = true;
    public DateTime NextCheckUtc { get; private set; } = DateTime.UtcNow.Add(Interval);
    public bool IsBusy => Volatile.Read(ref _busy) != 0;
    public bool Enabled { get { lock (_gate) return _enabled; } }
    public string LogDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "ssh-self-check");
    private sealed record Observation(Sample Value, DateTime CapturedUtc, int Streak);
    internal sealed record Sample(int Pid, long CreatedTicks, double CpuSeconds);
    internal sealed record Snapshot(string Computer, DateTime CapturedUtc, int Cores, Sample[] Processes, double CpuMilliseconds, double ElapsedMilliseconds, double ProcessCpuMilliseconds);
    private static readonly Dictionary<string, string> Targets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["47.242.21.57"] = "IZYUVP8T0UYQWEZ", ["47.243.175.77"] = "IZJXZ6YKX3LSCVZ"
    };

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _previous.Clear();
            NextCheckUtc = DateTime.UtcNow.Add(Interval);
        }
        Record("全部", enabled ? "已恢复；重新累计连续样本。" : "已暂停；不再发起新的检查。");
    }

    public string Describe()
    {
        lock (_gate)
            return $"SSH 自动自检：{(_enabled ? "已启用" : "已暂停")} · {(IsBusy ? "检查中" : "等待下一轮")}\r\n" +
                $"范围：57、77；每 2 分钟一次；下次：{NextCheckUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}\r\n" +
                "连续 3 个完整间隔平均占用不少于 70% 单核后复核，首次建立基线约需 6 分钟。\r\n" +
                "复核要求：SSH 主服务直属子进程、SYSTEM 身份、无子任务、无其他活动 SSH 连接、无读写变化。\r\n" +
                "每台每轮最多处理 1 个；发布/SQL 任务忙、身份不明或读取失败时跳过。关闭启动器即停止。\r\n" +
                $"审计记录：{LogDirectory}\r\n\r\n" + string.Join("\r\n", _history);
    }

    /// <summary>由 UI 定时器调用；重复调用不重叠，配置变化、失败和任务繁忙都会断开连续证据。</summary>
    public async Task TickAsync(IReadOnlyList<ServiceConfig> services, string blockReason)
    {
        if (!Enabled || _stop.IsCancellationRequested || DateTime.UtcNow < NextCheckUtc || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        try
        {
            if (!string.IsNullOrEmpty(blockReason))
            {
                lock (_gate) _previous.Clear();
                Record("全部", "本轮跳过：" + blockReason);
                return;
            }
            var settings = services.Select(s => s.Publish.Copy()).Where(s => Targets.ContainsKey(s.Host) && s.Port == 22)
                .GroupBy(s => s.Host, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
            if (settings.Length == 0) Record("全部", "未找到 57/77 的已保存连接，请在 SFTP 配置中核对。");
            foreach (var target in settings)
            {
                if (_stop.IsCancellationRequested || !Enabled) break;
                await Task.Run(() => Check(target), _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Record("全部", "自检未完成：" + ex.GetType().Name + "；本轮不再处理。"); }
        finally { NextCheckUtc = DateTime.UtcNow.Add(Interval); Interlocked.Exchange(ref _busy, 0); }
    }

    private void Check(RemotePublishSettings settings)
    {
        var host = settings.Host;
        var key = host + "|" + RemoteRuntimeMonitor.ConfigurationKey(settings);
        try
        {
            if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint)) throw new InvalidOperationException("缺少已确认主机指纹");
            // 每台服务器只有一条 SSH 连接；不为采样额外建立 SFTP 会话，也不接受新指纹。
            using var connection = new RemotePublishManager.RemoteConnection(settings, _ => false);
            using var registration = _stop.Token.Register(() => connection.Ssh.Dispose());
            connection.Ssh.Connect();
            var json = Execute(connection, SampleScript);
            var snapshot = JsonSerializer.Deserialize<Snapshot>(json) ?? throw new IOException("缺少采样结果");
            if (!string.Equals(snapshot.Computer, Targets[host], StringComparison.OrdinalIgnoreCase) || snapshot.Cores < 1 || snapshot.Processes == null)
                throw new IOException("服务器身份或采样内容不符");
            var candidates = new List<Sample>();
            var lines = new List<string>();
            lock (_gate)
            {
                var seen = new HashSet<string>();
                foreach (var sample in snapshot.Processes)
                {
                    var id = key + "|" + sample.Pid;
                    seen.Add(id);
                    _previous.TryGetValue(id, out var previous);
                    var streak = previous == null ? 0 : NextStreak(previous.Value, sample, previous.CapturedUtc, snapshot.CapturedUtc, previous.Streak);
                    _previous[id] = new(sample, snapshot.CapturedUtc, streak);
                    if (streak > 0) lines.Add($"PID {sample.Pid} 连续异常 {streak}/3");
                    if (streak >= 3 && snapshot.CapturedUtc - new DateTime(sample.CreatedTicks, DateTimeKind.Utc) >= TimeSpan.FromMinutes(6)) candidates.Add(sample);
                }
                foreach (var stale in _previous.Keys.Where(k => k.StartsWith(host + "|", StringComparison.OrdinalIgnoreCase) && !seen.Contains(k)).ToArray()) _previous.Remove(stale);
            }
            Record(host, $"采样 {snapshot.Processes.Length} 个 SSH 进程；PowerShell 累计 CPU {snapshot.ProcessCpuMilliseconds:F0} ms（含启动），采样耗时 {snapshot.ElapsedMilliseconds:F0} ms。" +
                (lines.Count == 0 ? "未达到连续异常阈值。" : string.Join("；", lines)));
            if (candidates.Count == 0 || !Enabled || _stop.IsCancellationRequested) return;
            var candidate = candidates.OrderBy(s => s.CreatedTicks).First();
            // 先持久化意图，再发送有副作用的命令。日志不可写时自动停止处理。
            Record(host, $"开始安全复核 PID {candidate.Pid}，创建时间 UTC ticks={candidate.CreatedTicks}；未通过保护则跳过。", required: true);
            lock (_gate)
            {
                if (!_enabled || _stop.IsCancellationRequested) return;
            }
            var result = Execute(connection, BuildGuardScript(candidate, Targets[host]));
            Record(host, "复核结果：" + result, required: true);
            lock (_gate) _previous.Remove(key + "|" + candidate.Pid);
        }
        catch (Exception ex)
        {
            lock (_gate)
                foreach (var item in _previous.Keys.Where(k => k.StartsWith(host + "|", StringComparison.OrdinalIgnoreCase)).ToArray()) _previous.Remove(item);
            // 不显示远端命令、认证异常正文或配置；避免把凭据及长脚本写入 UI。
            Record(host, "本轮未完成（" + ex.GetType().Name + "）。身份、权限或连接需检查；连续计数已清零，结果不明时不重试终止。");
        }
    }

    internal static int NextStreak(Sample old, Sample current, DateTime before, DateTime now, int streak)
    {
        var seconds = (now - before).TotalSeconds;
        return current.CreatedTicks == old.CreatedTicks && current.Pid == old.Pid && seconds >= 110 && seconds <= 300 &&
            double.IsFinite(current.CpuSeconds) && current.CpuSeconds >= old.CpuSeconds &&
            (current.CpuSeconds - old.CpuSeconds) / seconds >= 0.70 ? Math.Min(3, streak + 1) : 0;
    }

    private void Record(string host, string message, bool required = false)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{host}] {message}";
        lock (_gate)
        {
            _history.Enqueue(line);
            while (_history.Count > 150) _history.Dequeue();
            try
            {
                Directory.CreateDirectory(LogDirectory);
                using var file = new FileStream(Path.Combine(LogDirectory, DateTime.Now.ToString("yyyyMMdd") + ".jsonl"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { TimeUtc = DateTime.UtcNow, Host = host, Message = message }) + "\n");
                file.Write(bytes);
                if (required) file.Flush(true);
            }
            catch
            {
                _enabled = false;
                _history.Enqueue("审计记录无法保存，自动自检已暂停。请检查日志目录权限和磁盘空间。");
                if (required) throw;
            }
        }
    }

    private static string Execute(RemotePublishManager.RemoteConnection connection, string script)
    {
        using var command = connection.Ssh.CreateCommand(BuildCommand(script));
        command.CommandTimeout = TimeSpan.FromSeconds(25);
        var result = command.Execute();
        if (command.ExitStatus != 0 || result.Length > 256 * 1024) throw new IOException("远端自检未正常完成");
        return result.Trim().TrimStart('\uFEFF');
    }

    internal static string BuildCommand(string script)
    {
        // 压缩后通过单条命令执行，避免长 stdin 会话及残留等待输入的 PowerShell。
        using var bytes = new MemoryStream();
        using (var zip = new GZipStream(bytes, CompressionLevel.SmallestSize, leaveOpen: true)) zip.Write(Encoding.UTF8.GetBytes(script));
        var wrapper = "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);" +
            "$b=[Convert]::FromBase64String('" + Convert.ToBase64String(bytes.ToArray()) + "');$m=[IO.MemoryStream]::new($b);" +
            "$z=[IO.Compression.GZipStream]::new($m,[IO.Compression.CompressionMode]::Decompress);$r=[IO.StreamReader]::new($z);" +
            "try{& ([scriptblock]::Create($r.ReadToEnd()))}catch{[Console]::Error.WriteLine($_.Exception.GetType().Name);exit 1}finally{$r.Dispose()}";
        // 两台 Windows OpenSSH 使用 cmd 入口；避免 EncodedCommand 二次 Base64 超过其 8191 字符上限。
        var command = "powershell.exe -NoProfile -NonInteractive -OutputFormat Text -Command \"" + wrapper + "\"";
        if (command.Length > 8000) throw new InvalidOperationException("自检命令超过安全长度");
        return command;
    }

    public void Dispose()
    {
        _stop.Cancel();
        lock (_gate) { _enabled = false; _previous.Clear(); }
    }

    internal const string SampleScript = """
$ErrorActionPreference='Stop'
$watch=[Diagnostics.Stopwatch]::StartNew();$self=[Diagnostics.Process]::GetCurrentProcess();$startCpu=$self.TotalProcessorTime.TotalMilliseconds
$rows=@(foreach($process in [Diagnostics.Process]::GetProcessesByName('sshd')){try{[ordered]@{Pid=$process.Id;CreatedTicks=$process.StartTime.ToUniversalTime().Ticks;CpuSeconds=$process.TotalProcessorTime.TotalSeconds}}catch{}finally{$process.Dispose()}})
$self.Refresh()
[ordered]@{Computer=$env:COMPUTERNAME;CapturedUtc=[datetime]::UtcNow.ToString('o');Cores=[Environment]::ProcessorCount;Processes=$rows;CpuMilliseconds=$self.TotalProcessorTime.TotalMilliseconds-$startCpu;ElapsedMilliseconds=$watch.Elapsed.TotalMilliseconds;ProcessCpuMilliseconds=$self.TotalProcessorTime.TotalMilliseconds}|ConvertTo-Json -Depth 4 -Compress
""";

    internal static string BuildGuardScript(Sample target, string computer) =>
        "$targetPid=" + target.Pid + ";$targetTicks=" + target.CreatedTicks + ";$expectedComputer='" + computer + "'\n" + GuardScript;

    internal const string GuardScript = """
$ErrorActionPreference='Stop'
if($env:COMPUTERNAME -cne $expectedComputer){throw 'HostMismatch'}
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
public static class SshGuardNative {
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct PE { public uint size,usage,pid; public IntPtr heap; public uint module,threads,parent; public int priority; public uint flags; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string name; }
 [StructLayout(LayoutKind.Sequential)] public struct IO { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
 [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool Process32FirstW(IntPtr h,ref PE e);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool Process32NextW(IntPtr h,ref PE e);
 [DllImport("kernel32.dll",SetLastError=true)] public static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll",SetLastError=true)] public static extern bool CloseHandle(IntPtr h);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(IntPtr h,out long created,out long exited,out long kernel,out long user);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryFullProcessImageName(IntPtr h,uint flags,StringBuilder path,ref uint size);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessIoCounters(IntPtr h,out IO value);
 [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(IntPtr h,uint exitCode);
 [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(IntPtr h,uint ms);
 [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr OpenSCManager(string machine,string db,uint access);
 [DllImport("advapi32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr OpenService(IntPtr manager,string name,uint access);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool QueryServiceStatusEx(IntPtr service,int level,IntPtr data,int size,out int needed);
 [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);
 [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
 [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process,int info,IntPtr buffer,int size,out int needed);
 [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int tableClass,uint reserved);
 static void Require(bool value) { if(!value) throw new Win32Exception(Marshal.GetLastWin32Error()); }
 public static Dictionary<int,int> Parents() {
  var result=new Dictionary<int,int>();var h=CreateToolhelp32Snapshot(2,0);if(h==new IntPtr(-1))throw new Win32Exception();
  try {var e=new PE();e.size=(uint)Marshal.SizeOf(typeof(PE));Require(Process32FirstW(h,ref e));do{result[(int)e.pid]=(int)e.parent;}while(Process32NextW(h,ref e));if(Marshal.GetLastWin32Error()!=18)throw new Win32Exception();return result;}finally{CloseHandle(h);}
 }
 public static int ServicePid() {
  var manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)throw new Win32Exception();IntPtr service=IntPtr.Zero,b=IntPtr.Zero;
  try {service=OpenService(manager,"sshd",4);if(service==IntPtr.Zero)throw new Win32Exception();b=Marshal.AllocHGlobal(36);int needed;Require(QueryServiceStatusEx(service,0,b,36,out needed));if(Marshal.ReadInt32(b,4)!=4)throw new Exception("ServiceNotRunning");return Marshal.ReadInt32(b,28);}finally{if(b!=IntPtr.Zero)Marshal.FreeHGlobal(b);if(service!=IntPtr.Zero)CloseServiceHandle(service);CloseServiceHandle(manager);}
 }
 public static long Created(IntPtr h) {long c,e,k,u;Require(GetProcessTimes(h,out c,out e,out k,out u));return DateTime.FromFileTimeUtc(c).Ticks;}
 public static double Cpu(IntPtr h) {long c,e,k,u;Require(GetProcessTimes(h,out c,out e,out k,out u));return (k+u)/10000000.0;}
 public static string Path(IntPtr h) {var b=new StringBuilder(32768);uint n=32768;Require(QueryFullProcessImageName(h,0,b,ref n));return b.ToString();}
 public static IO Counters(IntPtr h) {IO value;Require(GetProcessIoCounters(h,out value));return value;}
 public static string Owner(IntPtr h) {IntPtr token;Require(OpenProcessToken(h,8,out token));try{using(var identity=new WindowsIdentity(token))return identity.User.Value;}finally{CloseHandle(token);}}
 public static string Command(IntPtr h) {var b=Marshal.AllocHGlobal(65536);try{int n;if(NtQueryInformationProcess(h,60,b,65536,out n)!=0)throw new Exception("CommandUnavailable");int len=(ushort)Marshal.ReadInt16(b);var p=Marshal.ReadIntPtr(b,IntPtr.Size==8?8:4);if(len<1||p.ToInt64()<b.ToInt64()||p.ToInt64()+len>b.ToInt64()+65536)throw new Exception("CommandInvalid");return Marshal.PtrToStringUni(p,len/2);}finally{Marshal.FreeHGlobal(b);}}
 // Windows 可把会话 TCP 归到监听主进程，所以不能只检查目标 PID 是否拥有 socket。
 public static bool OnlyInspectionConnection(int targetPid,string connection) {
  var parts=(connection??"").Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);if(parts.Length!=4)throw new Exception("SessionUnknown");
  var peer=IPAddress.Parse(parts[0]);int peerPort=int.Parse(parts[1]),serverPort=int.Parse(parts[3]);bool found=false;
  foreach(int family in new[]{2,23}){int size=0;uint rc=GetExtendedTcpTable(IntPtr.Zero,ref size,false,family,5,0);if(rc!=122)throw new Exception("TcpUnavailable");var b=Marshal.AllocHGlobal(size);
   try{rc=GetExtendedTcpTable(b,ref size,false,family,5,0);if(rc!=0)throw new Exception("TcpChanged");int count=Marshal.ReadInt32(b),stride=family==2?24:56;if(count<0||4L+count*(long)stride>size)throw new Exception("TcpInvalid");
    for(int i=0;i<count;i++){int row=4+i*stride;int state=Marshal.ReadInt32(b,row+(family==2?0:48)),owner=Marshal.ReadInt32(b,row+(family==2?20:52));int lp=row+(family==2?8:20),rp=row+(family==2?16:44);int local=Marshal.ReadByte(b,lp)*256+Marshal.ReadByte(b,lp+1),remote=Marshal.ReadByte(b,rp)*256+Marshal.ReadByte(b,rp+1);
     if(owner==targetPid&&state!=1&&state!=11&&state!=12)return false;
     if(local!=serverPort||state==2||state==1||state==11||state==12)continue;
     byte[] addr=new byte[family==2?4:16];Marshal.Copy(IntPtr.Add(b,row+(family==2?12:24)),addr,0,addr.Length);var ip=new IPAddress(addr);
     if(state==5&&remote==peerPort&&ip.MapToIPv6().Equals(peer.MapToIPv6()))found=true;else return false;
    }
   }finally{Marshal.FreeHGlobal(b);}
  }return found;
 }
 public static void EndHeldProcess(IntPtr h,long ticks) {if(Created(h)!=ticks)throw new Exception("IdentityChanged");Require(TerminateProcess(h,0));if(WaitForSingleObject(h,3000)!=0)throw new Exception("ExitUnconfirmed");}
}
'@
$handle=[IntPtr]::Zero;$serviceHandle=[IntPtr]::Zero;$terminationAttempted=$false
try {
 $servicePid=[SshGuardNative]::ServicePid()
 if($targetPid -eq $servicePid -or $targetPid -eq $PID){throw 'ProtectedProcess'}
 $handle=[SshGuardNative]::OpenProcess(0x101001,$false,$targetPid)
 if($handle -eq [IntPtr]::Zero){throw 'TargetUnavailable'}
 $serviceHandle=[SshGuardNative]::OpenProcess(0x1000,$false,$servicePid)
 if($serviceHandle -eq [IntPtr]::Zero){throw 'ServiceUnavailable'}
 $serviceTicks=[SshGuardNative]::Created($serviceHandle)
 $path=[SshGuardNative]::Path($handle)
 $expectedPath=[IO.Path]::GetFullPath((Join-Path $env:WINDIR 'System32/OpenSSH/sshd.exe'))
 function Assert-Identity {
  if([SshGuardNative]::Created($handle) -ne $targetTicks -or [SshGuardNative]::ServicePid() -ne $servicePid -or [SshGuardNative]::Created($serviceHandle) -ne $serviceTicks -or $serviceTicks -ge $targetTicks){throw 'IdentityChanged'}
  if(![SshGuardNative]::Path($handle).Equals($expectedPath,[StringComparison]::OrdinalIgnoreCase) -or ![SshGuardNative]::Path($serviceHandle).Equals($expectedPath,[StringComparison]::OrdinalIgnoreCase)){throw 'PathMismatch'}
  if([SshGuardNative]::Owner($handle) -ne 'S-1-5-18'){throw 'OwnerMismatch'}
  $cmd=[SshGuardNative]::Command($handle).Trim()
  if($cmd -notmatch ('^"?'+[regex]::Escape($expectedPath)+'"?\s+-R$')){throw 'CommandMismatch'}
  $parents=[SshGuardNative]::Parents()
  if(!$parents.ContainsKey($targetPid) -or $parents[$targetPid] -ne $servicePid -or $parents.Values -contains $targetPid){throw 'HasChildrenOrWrongParent'}
  $ancestor=$PID;for($i=0;$i -lt 32 -and $parents.ContainsKey($ancestor);$i++){if($ancestor -eq $targetPid){throw 'InspectionSession'};$ancestor=$parents[$ancestor]}
  if(![SshGuardNative]::OnlyInspectionConnection($targetPid,$env:SSH_CONNECTION)){throw 'ActiveOrUnknownConnection'}
 }
 Assert-Identity
 $io=[SshGuardNative]::Counters($handle);$cpu=[SshGuardNative]::Cpu($handle);$watch=[Diagnostics.Stopwatch]::StartNew()
 Start-Sleep -Seconds 3
 Assert-Identity
 $after=[SshGuardNative]::Counters($handle);$cpuDelta=[SshGuardNative]::Cpu($handle)-$cpu
 if($io.ReadOps -ne $after.ReadOps -or $io.WriteOps -ne $after.WriteOps -or $io.OtherOps -ne $after.OtherOps -or $io.ReadBytes -ne $after.ReadBytes -or $io.WriteBytes -ne $after.WriteBytes -or $io.OtherBytes -ne $after.OtherBytes){throw 'IoActivity'}
 if($cpuDelta/$watch.Elapsed.TotalSeconds -lt 0.70){throw 'CpuRecovered'}
 $terminationAttempted=$true
 [SshGuardNative]::EndHeldProcess($handle,$targetTicks)
 [ordered]@{Status='Terminated';Pid=$targetPid;CreatedTicks=$targetTicks;CpuDeltaSeconds=$cpuDelta;ReadWriteUnchanged=$true;Utc=[datetime]::UtcNow}|ConvertTo-Json -Compress
} catch {
 [ordered]@{Status=if($terminationAttempted){'ResultUnknown'}else{'Skipped'};Pid=$targetPid;CreatedTicks=$targetTicks;Reason=$_.Exception.Message;Utc=[datetime]::UtcNow}|ConvertTo-Json -Compress
} finally {if($handle -ne [IntPtr]::Zero){[void][SshGuardNative]::CloseHandle($handle)};if($serviceHandle -ne [IntPtr]::Zero){[void][SshGuardNative]::CloseHandle($serviceHandle)}}
""";
}
