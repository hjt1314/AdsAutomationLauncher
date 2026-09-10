using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>服务运行状态快照。</summary>
public class ServiceStatus
{
    /// <summary>实例数量（0=未运行，1=运行中，>1=多开）。</summary>
    public int InstanceCount { get; init; }

    public bool IsRunning => InstanceCount > 0;
    public bool IsMultiOpen => InstanceCount > 1;

    public override string ToString() => InstanceCount switch
    {
        0 => "未运行",
        1 => "运行中",
        _ => $"多开({InstanceCount}个)",
    };
}

/// <summary>
/// 负责启动/停止 cmd 窗口，以及检测存活与多开。
/// 检测方案：每个服务启动的 cmd 窗口带唯一标题 "[服务名标记]"，通过枚举
/// 窗口标题匹配实例；同时跟踪本应用启动的进程 PID 作为兜底。
/// </summary>
public static class ProcessManager
{
    // ---------- Win32 ----------
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    // ---------- 状态 ----------

    /// <summary>当前应用启动、尚未退出的 cmd 进程（PID → 服务名标记）。</summary>
    private static readonly Dictionary<int, string> TrackedProcesses = new();

    private static readonly object SyncLock = new();

    /// <summary>
    /// 生成窗口标题标记：名字(可读) + Id 短码(唯一)。
    /// 检测基于 Id，因此即使两个服务重名也不会互相误判多开。
    /// </summary>
    public static string BuildTitleMark(ServiceConfig svc)
    {
        var sb = new StringBuilder();
        foreach (var c in svc.Name)
        {
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        }
        // 正常情况下 Id 由 ConfigStore 保证唯一；为空时退回纯名字标记
        var shortId = string.IsNullOrWhiteSpace(svc.Id) ? "" : svc.Id[..Math.Min(8, svc.Id.Length)];
        return shortId.Length > 0 ? $"[{sb}_{shortId}]" : $"[{sb}]";
    }

    /// <summary>
    /// 检测某服务的运行状态：0=未运行，1=运行中，>1=多开。
    /// 跨进程可见（即使本应用重启也能检测到之前启动的 cmd 窗口）。
    /// </summary>
    public static ServiceStatus GetStatus(ServiceConfig svc)
    {
        var mark = BuildTitleMark(svc);
        var windowPids = FindWindowsByTitle(mark);
        var instancePids = new HashSet<int>(windowPids);

        // 兜底：本应用跟踪的进程若还存活且不在窗口匹配中，也计入
        lock (SyncLock)
        {
            foreach (var (pid, pidMark) in TrackedProcesses)
            {
                if (pidMark == mark && IsProcessAlive(pid))
                    instancePids.Add(pid);
            }
        }

        return new ServiceStatus { InstanceCount = instancePids.Count };
    }

    /// <summary>启动 cmd：在工作目录下执行命令，窗口标题带服务标记。</summary>
    /// <returns>成功返回 true；失败返回 false 并填充 error。</returns>
    public static bool Start(ServiceConfig svc, out string error)    {
        error = "";

        if (string.IsNullOrWhiteSpace(svc.Name))
        {
            error = "服务名不能为空";
            return false;
        }
        if (string.IsNullOrWhiteSpace(svc.WorkingDirectory) ||
            !Directory.Exists(svc.WorkingDirectory))
        {
            error = $"工作目录不存在：{svc.WorkingDirectory}";
            return false;
        }
        if (string.IsNullOrWhiteSpace(svc.Command))
        {
            error = "命令不能为空";
            return false;
        }

        try
        {
            var mark = BuildTitleMark(svc);
            // cmd /k 保持窗口打开：title 设置标题，然后执行命令
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/k title {mark} && {svc.Command}",
                WorkingDirectory = svc.WorkingDirectory,
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal,
            };

            var proc = Process.Start(psi);
            if (proc == null)
            {
                error = "Process.Start 返回 null";
                return false;
            }

            lock (SyncLock)
            {
                TrackedProcesses[proc.Id] = mark;
            }

            // 短暂等待，确认进程没有立即退出（例如命令错误立即崩溃）
            Thread.Sleep(500);
            if (proc.HasExited)
            {
                lock (SyncLock)
                {
                    TrackedProcesses.Remove(proc.Id);
                }
                error = $"cmd 启动后立即退出，退出码 {proc.ExitCode}。请检查工作目录与命令。";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 停止某服务的所有实例：杀掉 cmd 及其子进程树。
    /// 返回被杀掉的实例数量。
    /// </summary>
    public static int Stop(ServiceConfig svc)
    {
        var mark = BuildTitleMark(svc);
        var pids = new HashSet<int>(FindWindowsByTitle(mark));

        lock (SyncLock)
        {
            foreach (var (pid, pidMark) in TrackedProcesses)
            {
                if (pidMark == mark && IsProcessAlive(pid))
                    pids.Add(pid);
            }
        }

        foreach (var pid in pids)
        {
            KillProcessTree(pid);
        }

        lock (SyncLock)
        {
            foreach (var pid in pids)
            {
                TrackedProcesses.Remove(pid);
            }
        }

        return pids.Count;
    }

    /// <summary>
    /// 停止前预览：返回将被停止的窗口标题列表（用于确认框展示，方便排查误杀）。
    /// 与 Stop 使用完全相同的匹配逻辑。
    /// </summary>
    public static List<string> PreviewStop(ServiceConfig svc)
    {
        var mark = BuildTitleMark(svc);
        var titles = new List<string>();

        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;
            if (GetWindowThreadProcessId(hWnd, out uint pid) == 0 || pid == 0)
                return true;
            if (!IsProcessName((int)pid, "cmd"))
                return true;

            var sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();
            var m = ExtractTitleMark(title);

            if (string.Equals(m, mark, StringComparison.OrdinalIgnoreCase))
                titles.Add($"[PID {pid}] {title}");

            return true;
        }, IntPtr.Zero);

        return titles;
    }

    /// <summary>
    /// 生成诊断信息：列出所有可见窗口 + 每个服务的标记与匹配结果，
    /// 用于排查"误判多开"等检测问题。
    /// </summary>
    public static string BuildDiagnostics(IReadOnlyList<ServiceConfig> services)
    {
        var sb = new StringBuilder();
        sb.AppendLine("===== 可见窗口列表 =====");
        var windows = EnumerateVisibleWindows();
        foreach (var w in windows.OrderBy(w => w.Title, StringComparer.Ordinal))
        {
            var procName = GetProcessName(w.Pid);
            sb.AppendLine($"  [{procName}] PID={w.Pid}  标题: {w.Title}");
        }

        sb.AppendLine();
        sb.AppendLine("===== 服务检测 =====");
        foreach (var svc in services)
        {
            var mark = BuildTitleMark(svc);
            var status = GetStatus(svc);
            sb.AppendLine($"  服务: {svc.Name}");
            sb.AppendLine($"    标记: {mark}");
            sb.AppendLine($"    状态: {status.InstanceCount} 个实例 ({(status.IsMultiOpen ? "多开" : status.IsRunning ? "运行中" : "未运行")})");
        }
        return sb.ToString();
    }

    /// <summary>枚举所有可见窗口（标题非空），返回 (PID, 标题)。</summary>
    public static List<(int Pid, string Title)> EnumerateVisibleWindows()
    {
        var list = new List<(int, string)>();
        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;
            var sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, sb.Capacity);
            if (sb.Length == 0)
                return true;
            uint pid = 0;
            GetWindowThreadProcessId(hWnd, out pid);
            list.Add(((int)pid, sb.ToString()));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static string GetProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return "?";
        }
    }

    // ---------- 内部 ----------

    /// <summary>
    /// 枚举所有可见窗口，返回标题标记与指定标记完全一致的 cmd.exe 窗口所属 PID。
    /// 匹配规则（避免误判多开）：
    ///  1. 只统计 cmd.exe 进程的窗口，排除浏览器/IDE 等其他软件窗口；
    ///  2. 提取窗口标题中的「[...]」标记段做全等比较，而不是子串 Contains，
    ///     防止相似标题或残留窗口互相干扰。
    /// </summary>
    private static List<int> FindWindowsByTitle(string titleMark)
    {
        var pids = new List<int>();

        EnumWindows((hWnd, lParam) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;

            // 1) 只认 cmd.exe 进程的窗口
            if (GetWindowThreadProcessId(hWnd, out uint pid) == 0 || pid == 0)
                return true;
            if (!IsProcessName((int)pid, "cmd"))
                return true;

            // 2) 提取标题中的标记段，全等比较
            var sb = new StringBuilder(512);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();
            var mark = ExtractTitleMark(title);

            if (string.Equals(mark, titleMark, StringComparison.OrdinalIgnoreCase))
                pids.Add((int)pid);

            return true;
        }, IntPtr.Zero);

        return pids.Distinct().ToList();
    }

    /// <summary>
    /// 从窗口标题中提取「[...]」标记段。
    /// cmd 窗口标题形如「管理员: [Ads_Api_xxxx] - dotnet ...」，
    /// 我们只取第一对方括号之间的完整内容。
    /// </summary>
    private static string? ExtractTitleMark(string title)
    {
        var start = title.IndexOf('[');
        var end = title.IndexOf(']', start + 1);
        if (start < 0 || end <= start)
            return null;
        return title.Substring(start, end - start + 1);
    }

    private static bool IsProcessName(int pid, string name)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>taskkill 杀掉进程树（cmd 及其子进程，例如 dotnet）。</summary>
    private static void KillProcessTree(int pid)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "taskkill.exe",
                Arguments = $"/PID {pid} /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(3000);
        }
        catch
        {
            // 进程可能已退出，忽略
        }
    }
}
