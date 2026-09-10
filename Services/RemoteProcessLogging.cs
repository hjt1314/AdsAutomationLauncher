namespace AdsAutomationLauncher.Services;

/// <summary>供独立发布工作进程加载；把子进程输出直接写入文件，日志不依赖 SSH 或启动器存活。</summary>
internal static class RemoteProcessLogging
{
    internal const string Script = """
function Initialize-CapturedLaunch {
    if ('AdsLauncher.CapturedLaunch' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
namespace AdsLauncher {
    public sealed class CapturedLaunch : IDisposable {
        [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct StartupInfo {
            public int Size; public string Reserved, Desktop, Title;
            public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
            public ushort Show, ReservedSize; public IntPtr ReservedBytes, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo Startup; public IntPtr Attributes; }
        [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public uint Id, ThreadId; }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateFileW(string path, uint access, uint share, ref SecurityAttributes security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcessW(string app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInfo process);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        ProcessInfo process;
        bool committed;
        public int ProcessId { get { return (int)process.Id; } }
        static IntPtr Open(string path, bool input) {
            var security = new SecurityAttributes { Length=Marshal.SizeOf(typeof(SecurityAttributes)), Inherit=1 };
            var handle=CreateFileW(path, input ? 0x80000000u : 0x40000000u, 7, ref security, input ? 3u : 1u, 0x80, IntPtr.Zero);
            if (handle==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建运行日志或打开标准输入");
            return handle;
        }
        public static CapturedLaunch Prepare(string app, string command, string directory, string logDirectory) {
            IntPtr input=IntPtr.Zero, output=IntPtr.Zero, error=IntPtr.Zero, list=IntPtr.Zero, handles=IntPtr.Zero;
            bool initialized=false;
            try {
                input=Open("NUL",true);
                output=Open(Path.Combine(logDirectory,"stdout.log"),false);
                error=Open(Path.Combine(logDirectory,"stderr.log"),false);
                IntPtr size=IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref size);
                list=Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(list,1,0,ref size)) throw new Win32Exception(Marshal.GetLastWin32Error());
                initialized=true;
                handles=Marshal.AllocHGlobal(IntPtr.Size*3);
                Marshal.WriteIntPtr(handles,0,input); Marshal.WriteIntPtr(handles,IntPtr.Size,output); Marshal.WriteIntPtr(handles,IntPtr.Size*2,error);
                // 只继承三个标准流句柄，避免把发布锁等句柄带入业务进程。
                if (!UpdateProcThreadAttribute(list,0,new IntPtr(0x20002),handles,new IntPtr(IntPtr.Size*3),IntPtr.Zero,IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                var startup=new StartupInfoEx { Attributes=list, Startup=new StartupInfo { Size=Marshal.SizeOf(typeof(StartupInfoEx)), Flags=0x101, Show=0, Input=input, Output=output, Error=error } };
                var launch=new CapturedLaunch();
                // 无窗口、脱离作业、暂挂：写好进程身份后再运行，不留下无法追踪的启动实例。
                if (!CreateProcessW(app,new StringBuilder(command),IntPtr.Zero,IntPtr.Zero,true,0x09080004,IntPtr.Zero,directory,ref startup,out launch.process)) throw new Win32Exception(Marshal.GetLastWin32Error(),"后台启动失败");
                return launch;
            } finally {
                if (initialized) DeleteProcThreadAttributeList(list);
                if (list!=IntPtr.Zero) Marshal.FreeHGlobal(list);
                if (handles!=IntPtr.Zero) Marshal.FreeHGlobal(handles);
                if (input!=IntPtr.Zero) CloseHandle(input);
                if (output!=IntPtr.Zero) CloseHandle(output);
                if (error!=IntPtr.Zero) CloseHandle(error);
            }
        }
        public void Commit() {
            if (ResumeThread(process.Thread)==uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error(),"无法恢复后台进程执行");
            committed=true;
        }
        public void Dispose() {
            if (process.Process==IntPtr.Zero) return;
            if (!committed) { TerminateProcess(process.Process,1); WaitForSingleObject(process.Process,5000); }
            CloseHandle(process.Thread); CloseHandle(process.Process); process.Process=IntPtr.Zero;
        }
    }
}
'@
}

function Start-CapturedProcess([string]$command, [string]$directory) {
    $parts = [AdsLauncher.NativeArguments]::Split($command)
    $executable = (Get-Command -Name $parts[0] -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes(([string]$request.DllPath).Replace('/','\').ToUpperInvariant()))).Replace('-','') }
    finally { $algorithm.Dispose() }
    $batch = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff') + '-' + [Guid]::NewGuid().ToString('N')
    $logDirectory = Join-Path (Join-Path (Join-Path $stageRoot 'runtime') $key) $batch
    Assert-SafeTree $logDirectory
    [IO.Directory]::CreateDirectory($logDirectory) | Out-Null
    $metadataPath = Join-Path $logDirectory 'process.json'
    $metadata = @{ ProcessId = 0; CreatedUtc = ''; StartedUtc = [DateTime]::UtcNow.ToString('o'); DllPath = [string]$request.DllPath; LaunchError = ''; CodePage = [Text.Encoding]::Default.CodePage }
    $launch = $null
    try {
        $launch = [AdsLauncher.CapturedLaunch]::Prepare($executable, $command, $directory, $logDirectory)
        $record = Get-ProcessRecord $launch.ProcessId
        if ($null -eq $record) { throw '无法确认新进程身份，已取消本次启动。' }
        $metadata.ProcessId = [int]$record.ProcessId
        $metadata.CreatedUtc = $record.CreationDate.ToUniversalTime().ToString('o')
        [IO.File]::WriteAllText($metadataPath, (ConvertTo-Json -InputObject $metadata), [Text.UTF8Encoding]::new($false))
        Report ('运行日志：' + $logDirectory)
        $launch.Commit()
        return $record
    } catch {
        $metadata.LaunchError = $_.Exception.Message
        [IO.File]::WriteAllText($metadataPath, (ConvertTo-Json -InputObject $metadata), [Text.UTF8Encoding]::new($false))
        throw
    } finally { if ($null -ne $launch) { $launch.Dispose() } }
}

""";
}
