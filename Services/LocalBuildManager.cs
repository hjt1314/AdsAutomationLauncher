using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>本地源码构建打包结果。</summary>
public class BuildResult
{
    public bool Success { get; set; }
    public string OutputDir { get; set; } = "";
    /// <summary>本次完整发布包的绝对路径；只有成功结果可用于发布和回收构建工作区。</summary>
    public string PackagePath { get; set; } = "";
    /// <summary>本次后端构建独占的临时根；前端构建不另建临时根。</summary>
    public string TemporaryBuildRoot { get; set; } = "";
    /// <summary>最近最多 64 KiB 的 UTF-8 日志内容；完整日志在 LogPath，避免构建输出长期占用内存。</summary>
    public List<string> Log { get; } = new();
    /// <summary>独立于源码和构建临时目录保存的本次完整日志文件。</summary>
    public string LogPath { get; internal set; } = "";
    internal StreamWriter? LogWriter { get; set; }
    internal string? LogWriteError { get; set; }
    internal int LogBytes { get; set; }
    public int Copied { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>从本地源码构建并打包，构建产物与旧前端产物均保留，不依赖 Git。</summary>
public static class LocalBuildManager
{
    // 未确认子进程结束时保留源码锁至启动器退出，避免后续任务更换仍在写入的前端产物。
    private static readonly Dictionary<string, FileStream> UncertainFrontendBuilds = new(StringComparer.OrdinalIgnoreCase);
    private const string UncertainBuildMessage = "此源码目录的前端构建尚未确认结束；请确认构建进程已停止后重新打开启动器，再执行操作。";
    private const int LogTailBytes = 64 * 1024;
    private static readonly int LogNewLineBytes = Encoding.UTF8.GetByteCount(Environment.NewLine);
    private const int OutputChunkCharacters = 4096;
    private static readonly TimeSpan BuildStageTimeout = TimeSpan.FromSeconds(19 * 60 + 30);

    /// <summary>是否与本进程中尚未确认结束的前端构建源码目录相同或存在父子重叠。</summary>
    internal static bool HasUncertainBuild(string sourceDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory)) return false;
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        static string WithSeparator(string path) => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
        lock (UncertainFrontendBuilds)
            return UncertainFrontendBuilds.Keys.Any(uncertain =>
                string.Equals(source, uncertain, StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith(WithSeparator(uncertain), StringComparison.OrdinalIgnoreCase) ||
                uncertain.StartsWith(WithSeparator(source), StringComparison.OrdinalIgnoreCase));
    }

    private static void PreserveUncertainFrontendBuild(string sourceDirectory, FileStream buildLock)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        lock (UncertainFrontendBuilds) UncertainFrontendBuilds.Add(source, buildLock);
    }

    /// <summary>原有本地源码打包入口，与后端远程发布复用 dotnet publish 流程。</summary>
    public static BuildResult BuildPackage(string sourceDir, string projectPath, string zipPath, ServiceConfig? svc)
        => BuildBackendPackage(sourceDir, projectPath, zipPath, svc, false, null);

    /// <summary>先构建源码，再按远程发布规则打包；失败结果不得继续上传。</summary>
    public static BuildResult BuildPublishPackage(ServiceConfig svc, string zipPath, Action<string> log)
        => svc.Publish.Kind == PublishKind.StaticFiles
            ? BuildFrontendPackage(svc, zipPath, log)
            : BuildBackendPackage(svc.LocalSourceDir, svc.ProjectPath, zipPath, svc, true, log);

    /// <summary>校验源码构建所需的目录、项目和命令配置，不执行构建或连接服务器。</summary>
    public static List<string> ValidatePublishSource(ServiceConfig svc)
    {
        var errors = new List<string>();
        try
        {
            if (!Directory.Exists(svc.LocalSourceDir))
                throw new InvalidOperationException("本地源码目录不存在，请在“本地构建”中选择项目源码目录。");
            if (HasUncertainBuild(svc.LocalSourceDir)) throw new InvalidOperationException(UncertainBuildMessage);
            if (svc.Publish.Kind == PublishKind.DotNet) ResolveProject(svc.LocalSourceDir, svc.ProjectPath);
            else
            {
                GetFrontendOutput(svc.LocalSourceDir, svc.Publish.FrontendOutputDirectory);
                ResolveFrontendCommand(svc.LocalSourceDir, svc.Publish.FrontendBuildCommand);
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        return errors;
    }

    /// <summary>显式命令优先；留空时按包管理器和 build/build:pro 脚本识别，不安装依赖。</summary>
    public static string ResolveFrontendCommand(string sourceDir, string configured)
    {
        var packagePath = Path.Combine(sourceDir, "package.json");
        if (!File.Exists(packagePath)) throw new InvalidOperationException("前端源码目录中没有 package.json，请选择项目根目录，而不是 dist。");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (configured.Any(char.IsControl)) throw new InvalidOperationException("前端构建命令不能包含换行或控制字符。");
            return configured.Trim();
        }
        using var document = JsonDocument.Parse(File.ReadAllText(packagePath));
        var package = document.RootElement;
        if (!package.TryGetProperty("scripts", out var scripts) || scripts.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("package.json 中没有 scripts，请填写前端构建命令。");
        var script = scripts.TryGetProperty("build", out _) ? "build" :
            scripts.TryGetProperty("build:pro", out _) ? "build:pro" : "";
        if (script.Length == 0) throw new InvalidOperationException("没有找到 build 或 build:pro 脚本，请在“本地构建”中填写实际构建命令。");
        var declared = package.TryGetProperty("packageManager", out var manager) && manager.ValueKind == JsonValueKind.String
            ? manager.GetString() ?? "" : "";
        var runner = declared.StartsWith("pnpm@", StringComparison.OrdinalIgnoreCase) ? "pnpm" :
            declared.StartsWith("yarn@", StringComparison.OrdinalIgnoreCase) ? "yarn" :
            declared.StartsWith("npm@", StringComparison.OrdinalIgnoreCase) ? "npm" :
            File.Exists(Path.Combine(sourceDir, "pnpm-lock.yaml")) ? "pnpm" :
            File.Exists(Path.Combine(sourceDir, "yarn.lock")) ? "yarn" : "npm";
        return runner + " run " + script;
    }

    private static string ResolveProject(string sourceDir, string projectPath)
    {
        if (!Directory.Exists(sourceDir)) throw new InvalidOperationException("本地源码目录不存在：" + sourceDir);
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            var projects = ScanProjects(sourceDir);
            if (projects.Count != 1)
                throw new InvalidOperationException(projects.Count == 0
                    ? "源码目录中没有 .csproj，请选择后端源码目录。"
                    : "源码目录中有多个 .csproj，请在“本地构建”中选择实际要发布的启动项目。");
            return projects[0];
        }
        var full = Path.GetFullPath(Path.IsPathRooted(projectPath) ? projectPath : Path.Combine(sourceDir, projectPath));
        if (!full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            throw new InvalidOperationException("后端项目文件不存在或不是 .csproj：" + full);
        return full;
    }

    private static BuildResult BuildBackendPackage(string sourceDir, string projectPath, string zipPath,
        ServiceConfig? svc, bool remote, Action<string>? log)
    {
        var result = new BuildResult();
        var buildClock = Stopwatch.StartNew();
        try
        {
            OpenBuildLog(result);
            var projectFile = ResolveProject(sourceDir, projectPath);
            WaitForBuildMemory(result, log);
            var buildRoot = Path.Combine(Path.GetTempPath(), "AdsLauncherBuild", Guid.NewGuid().ToString("N"));
            result.TemporaryBuildRoot = Path.GetFullPath(buildRoot);
            var publishDir = Path.Combine(buildRoot, "publish");
            var artifactsDir = Path.Combine(buildRoot, "artifacts");
            result.OutputDir = publishDir;
            WriteLog(result, log, "正在构建后端源码：" + projectFile);
            WriteLog(result, log, "本次独立构建目录：" + artifactsDir);
            var start = new ProcessStartInfo { FileName = "dotnet", WorkingDirectory = Path.GetDirectoryName(projectFile)! };
            // 连同项目引用的 bin/obj 一起隔离，避免多个发布任务争用同一源码的中间产物。
            foreach (var argument in new[] { "publish", projectFile, "-c", "Release", "-o", publishDir, "--artifacts-path", artifactsDir,
                "--nologo", "-m:1", "--disable-build-servers", "/nr:false", "/p:UseSharedCompilation=false" })
                start.ArgumentList.Add(argument);
            if (!RunBuild(start, result, log, BuildStageTimeout - buildClock.Elapsed))
                throw new InvalidOperationException("dotnet publish 失败，未上传文件，请查看构建日志。");
            PackOutput(publishDir, zipPath, svc, remote, result, log);
        }
        catch (Exception ex) { result.Success = false; result.Errors.Add(ex.Message); WriteLog(result, log, ex.Message); }
        finally
        {
            if (!string.IsNullOrEmpty(result.OutputDir))
                WriteLog(result, log, "本次后端构建产物保留在：" + result.OutputDir);
            CloseBuildLog(result, log);
        }
        return result;
    }

    private static BuildResult BuildFrontendPackage(ServiceConfig svc, string zipPath, Action<string> log)
    {
        var result = new BuildResult();
        var buildClock = Stopwatch.StartNew();
        string? output = null, previous = null, recoveryRoot = null;
        var prepared = false;
        FileStream? buildLock = null;
        try
        {
            OpenBuildLog(result);
            var source = Path.GetFullPath(svc.LocalSourceDir);
            if (!Directory.Exists(source)) throw new InvalidOperationException("前端源码目录不存在：" + source);
            if (HasUncertainBuild(source)) throw new InvalidOperationException(UncertainBuildMessage);
            output = GetFrontendOutput(source, svc.Publish.FrontendOutputDirectory);
            var command = ResolveFrontendCommand(source, svc.Publish.FrontendBuildCommand);
            // 内存不足时尚未创建源码锁、移动旧产物或启动构建进程。
            WaitForBuildMemory(result, log);
            result.OutputDir = output;
            var lockPath = Path.Combine(source, ".ads-launcher-build.lock");
            AssertNoReparse(lockPath);
            try { buildLock = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new InvalidOperationException("此源码目录已有构建任务，或构建锁无法访问，请稍后重试。"); }
            recoveryRoot = Path.Combine(source, ".ads-launcher-build-backups", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..12]);
            previous = Path.Combine(recoveryRoot, "previous-output");
            AssertNoReparse(recoveryRoot);
            Directory.CreateDirectory(recoveryRoot);
            if (Directory.Exists(output))
            {
                MoveBuildOutput(output, previous, source);
                WriteLog(result, log, "旧前端产物已保留：" + previous);
            }
            // 先移开旧产物，要求构建重新生成；退出码为零也不能把旧 dist 当作本次结果。
            prepared = true;
            WriteLog(result, log, "正在构建前端源码：" + source);
            WriteLog(result, log, "执行前端构建命令：" + command);
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
                Arguments = "/d /s /c \"" + command + "\"",
                WorkingDirectory = source
            };
            if (!RunBuild(start, result, log, BuildStageTimeout - buildClock.Elapsed))
                throw new InvalidOperationException("前端构建失败，未上传文件；请查看日志并确认本机 Node.js、包管理器及依赖已准备好。");
            if (!Directory.Exists(output))
                throw new InvalidOperationException("构建命令已结束，但没有生成配置的前端产物目录：" + output);
            PackOutput(output, zipPath, svc, true, result, log);
            if (!result.Success) throw new InvalidOperationException("前端构建产物打包失败，未上传文件。");
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Errors.Add(ex.Message);
            WriteLog(result, log, ex.Message);
            if (ex is BuildStillRunningException && buildLock != null)
            {
                PreserveUncertainFrontendBuild(svc.LocalSourceDir, buildLock);
                buildLock = null;
                result.Errors.Add(UncertainBuildMessage);
                WriteLog(result, log, UncertainBuildMessage);
            }
            if (prepared && ex is not BuildStillRunningException)
            {
                try
                {
                    if (Directory.Exists(output!))
                        MoveBuildOutput(output!, Path.Combine(recoveryRoot!, "failed-output"), svc.LocalSourceDir);
                    if (Directory.Exists(previous!)) MoveBuildOutput(previous!, output!, svc.LocalSourceDir);
                    WriteLog(result, log, "已恢复构建前的前端产物；失败产物与记录目录保留在：" + recoveryRoot);
                }
                catch (Exception restore)
                {
                    result.Errors.Add("旧产物恢复未完成：" + restore.Message + "；保留目录：" + recoveryRoot);
                    WriteLog(result, log, result.Errors[^1]);
                }
            }
        }
        finally { buildLock?.Dispose(); CloseBuildLog(result, log); }
        return result;
    }

    private static string GetFrontendOutput(string sourceDir, string relative)
    {
        if (!RemotePublishManager.IsSafeRelativePath(relative))
            throw new InvalidOperationException("前端产物目录必须是源码目录内的相对路径，例如 dist。");
        var protectedNames = new[] { "src", "public", "node_modules", "packages", "apps", "scripts", "assets", "components", "pages", "tests" };
        if (relative.Replace('\\', '/').Split('/').Any(p => p.StartsWith('.') || protectedNames.Contains(p, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("前端产物目录不能指向源码、依赖或隐藏目录，请填写构建输出目录，例如 dist。");
        var output = Path.GetFullPath(Path.Combine(sourceDir, relative));
        AssertWithinSource(output, sourceDir);
        AssertNoReparse(output);
        if (File.Exists(output) || File.Exists(Path.Combine(output, "package.json")) || Directory.Exists(Path.Combine(output, "src")))
            throw new InvalidOperationException("前端产物目录被文件或源码项目占用，请检查配置：" + output);
        return output;
    }

    private static void AssertWithinSource(string path, string sourceDir)
    {
        var root = Path.GetFullPath(sourceDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("前端构建目录必须位于指定源码目录内。");
    }

    private static void AssertNoReparse(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("构建目录不能经过符号链接或联接点：" + current);
            current = Path.GetDirectoryName(current);
        }
    }

    private static void MoveBuildOutput(string from, string to, string sourceDir)
    {
        AssertWithinSource(from, sourceDir);
        AssertWithinSource(to, sourceDir);
        AssertNoReparse(from);
        AssertNoReparse(to);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    private static void PackOutput(string output, string zipPath, ServiceConfig? svc, bool remote,
        BuildResult result, Action<string>? log)
    {
        WriteLog(result, log, "正在打包本次构建产物：" + output);
        var package = UpdateManager.CreatePackage(output, zipPath, svc, remote);
        result.Copied = package.Copied;
        result.Skipped = package.Skipped;
        result.Failed = package.Failed;
        result.Errors.AddRange(package.Errors);
        result.Success = package.Failed == 0 && package.Copied > 0 && File.Exists(zipPath);
        if (result.Success) result.PackagePath = Path.GetFullPath(zipPath);
        if (package.Copied == 0) result.Errors.Add($"发布包为空，跳过 {package.Skipped} 个文件；请检查构建产物目录和跳过规则。");
        WriteLog(result, log, $"打包结果：{package.Copied} 个文件，跳过 {package.Skipped}，失败 {package.Failed}。");
    }

    private static void WriteLog(BuildResult result, Action<string>? log, string message)
    {
        lock (result.Log)
        {
            WriteFullLog(result, message + Environment.NewLine);
            AppendLogTail(result, message);
            log?.Invoke(message);
        }
    }

    private static void OpenBuildLog(BuildResult result)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdsAutomationLauncher", "BuildLogs", DateTime.UtcNow.ToString("yyyyMMdd"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, DateTime.UtcNow.ToString("HHmmss") + "-" + Guid.NewGuid().ToString("N") + ".log");
        result.LogWriter = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096, FileOptions.SequentialScan), new UTF8Encoding(false), 4096) { AutoFlush = true };
        result.LogPath = path;
    }

    private static void CloseBuildLog(BuildResult result, Action<string>? log)
    {
        if (result.LogPath.Length > 0) WriteLog(result, log, "完整构建日志：" + result.LogPath + "（内存仅保留最近 64 KiB）。");
        lock (result.Log)
        {
            try { result.LogWriter?.Dispose(); }
            catch (Exception ex) { result.LogWriteError ??= ex.Message; }
            result.LogWriter = null;
            if (result.LogWriteError != null)
            {
                result.Success = false;
                var message = "完整构建日志写入失败，未允许发布：" + result.LogWriteError;
                result.Errors.Add(message);
                AppendLogTail(result, message);
                log?.Invoke(message);
            }
        }
    }

    private static void WriteFullLog(BuildResult result, string text)
    {
        if (result.LogWriteError != null) return;
        try { result.LogWriter?.Write(text); }
        catch (Exception ex) { result.LogWriteError = ex.Message; }
    }

    private static void AppendLogTail(BuildResult result, string message)
    {
        message = KeepLogMessageTail(message, LogTailBytes - LogNewLineBytes);
        result.Log.Add(message);
        result.LogBytes += Encoding.UTF8.GetByteCount(message) + LogNewLineBytes;
        var remove = 0;
        // 同时限制短行数量，避免大量空行让字符串/列表元数据突破内存预期。
        while (result.LogBytes > LogTailBytes || result.Log.Count - remove > 1024)
        {
            var oldest = result.Log[remove];
            var oldestBytes = Encoding.UTF8.GetByteCount(oldest) + LogNewLineBytes;
            var keepBytes = oldestBytes - (result.LogBytes - LogTailBytes);
            if (result.Log.Count - remove <= 1024 && keepBytes > LogNewLineBytes)
            {
                var trimmed = KeepLogMessageTail(oldest, keepBytes - LogNewLineBytes);
                result.Log[remove] = trimmed;
                result.LogBytes -= oldestBytes - Encoding.UTF8.GetByteCount(trimmed) - LogNewLineBytes;
                break;
            }
            result.LogBytes -= oldestBytes;
            remove++;
        }
        if (remove > 0) result.Log.RemoveRange(0, remove);
    }

    private static string KeepLogMessageTail(string message, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(message) <= maxBytes) return message;
        var left = 0;
        var right = message.Length;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (Encoding.UTF8.GetByteCount(message.AsSpan(middle)) > maxBytes) left = middle + 1;
            else right = middle;
        }
        if (left < message.Length && char.IsLowSurrogate(message[left])) left++;
        return message[left..];
    }

    internal readonly record struct BuildMemoryStatus(ulong TotalBytes, ulong AvailableBytes);

    internal static void WaitForBuildMemory(BuildResult result, Action<string>? log,
        Func<BuildMemoryStatus>? readMemory = null, TimeSpan? maxWait = null, Action<TimeSpan>? wait = null)
    {
        var clock = Stopwatch.StartNew();
        var timeout = maxWait ?? TimeSpan.FromMinutes(2);
        var reported = false;
        while (true)
        {
            var memory = (readMemory ?? ReadBuildMemory)();
            if (memory.TotalBytes == 0 || memory.AvailableBytes > memory.TotalBytes)
                throw new InvalidOperationException("无法确认可用物理内存，未启动构建。");
            var reserve = Math.Max(2UL * 1024 * 1024 * 1024, memory.TotalBytes / 4);
            if (memory.AvailableBytes >= reserve)
            {
                if (reported) WriteLog(result, log, "可用物理内存已恢复，继续构建。");
                return;
            }
            if (!reported)
            {
                WriteLog(result, log, $"可用物理内存 {memory.AvailableBytes / (1024 * 1024)} MiB，开始构建前至少需要 {reserve / (1024 * 1024)} MiB 可用物理内存；最多等待 {timeout.TotalSeconds:0} 秒。");
                reported = true;
            }
            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new InvalidOperationException($"等待可用物理内存超时（{timeout.TotalSeconds:0} 秒），未启动构建；请停止其他高内存任务后重试。");
            (wait ?? Thread.Sleep)(remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5));
        }
    }

    private static BuildMemoryStatus ReadBuildMemory()
    {
        var memory = new NativeMemoryStatus { Length = (uint)Marshal.SizeOf<NativeMemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref memory))
            throw new InvalidOperationException("无法读取可用物理内存，未启动构建（Windows 错误 " + Marshal.GetLastWin32Error() + "）。");
        return new BuildMemoryStatus(memory.TotalPhysical, memory.AvailablePhysical);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref NativeMemoryStatus memory);

    private static bool RunBuild(ProcessStartInfo start, BuildResult result, Action<string>? log, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero) throw new TimeoutException("构建准备阶段已超时，未启动本地构建命令。");
        if (result.LogWriteError != null) throw new IOException("无法保存完整构建日志，未启动构建：" + result.LogWriteError);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动本地构建命令。");
        using var cancelRead = new CancellationTokenSource();
        async Task ReadOutput(StreamReader reader)
        {
            var buffer = new char[OutputChunkCharacters];
            var line = new StringBuilder(OutputChunkCharacters);
            var pendingCarriageReturn = false;
            var pendingHighSurrogate = '\0';
            void EmitLine()
            {
                var text = line.ToString();
                line.Clear();
                lock (result.Log) { AppendLogTail(result, text); log?.Invoke(text); }
            }
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer.AsMemory(), cancelRead.Token)) > 0)
                {
                    // stdout/stderr 共用日志文件；单个代理对不能跨两路写入交错而损坏。
                    var rawCount = count;
                    if (char.IsHighSurrogate(buffer[count - 1])) rawCount--;
                    var raw = (pendingHighSurrogate == '\0' ? "" : pendingHighSurrogate.ToString()) + new string(buffer, 0, rawCount);
                    pendingHighSurrogate = rawCount == count ? '\0' : buffer[count - 1];
                    lock (result.Log) WriteFullLog(result, raw);
                    for (var i = 0; i < count; i++)
                    {
                        var ch = buffer[i];
                        if (ch == '\n' && pendingCarriageReturn) { pendingCarriageReturn = false; continue; }
                        pendingCarriageReturn = ch == '\r';
                        if (ch is '\r' or '\n') EmitLine();
                        else
                        {
                            line.Append(ch);
                            if (line.Length >= OutputChunkCharacters && !char.IsHighSurrogate(ch)) EmitLine();
                        }
                    }
                }
                if (pendingHighSurrogate != '\0')
                    lock (result.Log) WriteFullLog(result, pendingHighSurrogate.ToString());
                if (line.Length > 0) EmitLine();
            }
            catch (OperationCanceledException) when (cancelRead.IsCancellationRequested) { }
        }
        var readers = Task.WhenAll(ReadOutput(process.StandardOutput), ReadOutput(process.StandardError));
        var clock = Stopwatch.StartNew();
        try
        {
            while (!process.WaitForExit(500))
            {
                if (readers.IsFaulted) readers.GetAwaiter().GetResult();
                if (result.LogWriteError != null) throw new IOException("无法保存完整构建日志：" + result.LogWriteError);
                if (clock.Elapsed >= timeout) throw new TimeoutException("本地构建阶段超时，已请求停止本次构建进程，未上传文件。");
            }
            if (!readers.Wait(TimeSpan.FromSeconds(10)))
                throw new BuildStillRunningException("构建命令已退出，但其子进程仍占用输出流；未确认构建结束，产物保持原位，未上传文件。");
            readers.GetAwaiter().GetResult();
            if (result.LogWriteError != null) throw new IOException("无法保存完整构建日志：" + result.LogWriteError);
            WriteLog(result, log, "构建命令退出码：" + process.ExitCode);
            return process.ExitCode == 0;
        }
        catch
        {
            try { if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } } catch { }
            if (!process.HasExited) throw new BuildStillRunningException("构建失败且未能确认进程已停止；旧产物和当前产物均保持原位，未上传文件。");
            throw;
        }
        finally
        {
            cancelRead.Cancel();
            try { readers.Wait(TimeSpan.FromSeconds(1)); } catch { }
        }
    }

    private sealed class BuildStillRunningException(string message) : IOException(message);

    /// <summary>扫描目录下所有 .csproj，排除 bin/obj。</summary>
    public static List<string> ScanProjects(string sourceDir)
    {
        var list = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(sourceDir, "*.csproj", SearchOption.AllDirectories))
            {
                if (f.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) || f.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                list.Add(f);
            }
        }
        catch { }
        return list;
    }
}
