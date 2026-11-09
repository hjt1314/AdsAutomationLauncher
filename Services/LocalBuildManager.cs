using System.Diagnostics;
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
    public List<string> Log { get; } = new();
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
        try
        {
            var projectFile = ResolveProject(sourceDir, projectPath);
            var buildRoot = Path.Combine(Path.GetTempPath(), "AdsLauncherBuild", Guid.NewGuid().ToString("N"));
            result.TemporaryBuildRoot = Path.GetFullPath(buildRoot);
            var publishDir = Path.Combine(buildRoot, "publish");
            var artifactsDir = Path.Combine(buildRoot, "artifacts");
            result.OutputDir = publishDir;
            WriteLog(result, log, "正在构建后端源码：" + projectFile);
            WriteLog(result, log, "本次独立构建目录：" + artifactsDir);
            var start = new ProcessStartInfo { FileName = "dotnet", WorkingDirectory = Path.GetDirectoryName(projectFile)! };
            // 连同项目引用的 bin/obj 一起隔离，避免多个发布任务争用同一源码的中间产物。
            foreach (var argument in new[] { "publish", projectFile, "-c", "Release", "-o", publishDir, "--artifacts-path", artifactsDir, "--nologo" })
                start.ArgumentList.Add(argument);
            // 命名进程依赖 Windows apphost，保留目标项目自身的运行时与架构选择。
            if (remote && svc != null && !string.IsNullOrEmpty(RemotePublishManager.ResolveSettings(svc).ProcessName))
                start.ArgumentList.Add("-p:UseAppHost=true");
            if (!RunBuild(start, result, log))
                throw new InvalidOperationException("dotnet publish 失败，未上传文件，请查看构建日志。");
            PackOutput(publishDir, zipPath, svc, remote, result, log);
        }
        catch (Exception ex) { result.Success = false; result.Errors.Add(ex.Message); WriteLog(result, log, ex.Message); }
        finally
        {
            if (!string.IsNullOrEmpty(result.OutputDir))
                WriteLog(result, log, "本次后端构建产物保留在：" + result.OutputDir);
        }
        return result;
    }

    private static BuildResult BuildFrontendPackage(ServiceConfig svc, string zipPath, Action<string> log)
    {
        var result = new BuildResult();
        string? output = null, previous = null, recoveryRoot = null;
        var prepared = false;
        FileStream? buildLock = null;
        try
        {
            var source = Path.GetFullPath(svc.LocalSourceDir);
            if (!Directory.Exists(source)) throw new InvalidOperationException("前端源码目录不存在：" + source);
            if (HasUncertainBuild(source)) throw new InvalidOperationException(UncertainBuildMessage);
            output = GetFrontendOutput(source, svc.Publish.FrontendOutputDirectory);
            var command = ResolveFrontendCommand(source, svc.Publish.FrontendBuildCommand);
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
            if (!RunBuild(start, result, log))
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
        finally { buildLock?.Dispose(); }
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
        lock (result.Log) { result.Log.Add(message); log?.Invoke(message); }
    }

    private static bool RunBuild(ProcessStartInfo start, BuildResult result, Action<string>? log)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WindowStyle = ProcessWindowStyle.Hidden;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动本地构建命令。");
        async Task ReadLines(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line) WriteLog(result, log, line);
        }
        var output = ReadLines(process.StandardOutput);
        var error = ReadLines(process.StandardError);
        if (!process.WaitForExit(20 * 60 * 1000))
        {
            try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); } catch { }
            if (!process.HasExited) throw new BuildStillRunningException("构建超时且未能确认进程已停止；旧产物和当前产物均保持原位，未上传文件。");
            throw new TimeoutException("本地构建超过 20 分钟，已停止本次构建进程，未上传文件。");
        }
        var readers = Task.WhenAll(output, error);
        if (!readers.Wait(TimeSpan.FromSeconds(10)))
            throw new BuildStillRunningException("构建命令已退出，但其子进程仍占用输出流；未确认构建结束，产物保持原位，未上传文件。");
        readers.GetAwaiter().GetResult();
        WriteLog(result, log, "构建命令退出码：" + process.ExitCode);
        return process.ExitCode == 0;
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
