using System.IO.Compression;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>更新结果。</summary>
public class UpdateResult
{
    public int Copied { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> CopiedFiles { get; } = new();
    public List<string> SkippedFiles { get; } = new();
}

/// <summary>更新预览条目。</summary>
public class UpdatePreviewItem
{
    public string EntryPath { get; init; } = "";
    public string TargetPath { get; init; } = "";
    public bool Skipped { get; init; }
    public bool Exists { get; init; }
    public string SkipReason { get; init; } = "";
}

/// <summary>
/// 服务文件更新：把 zip 压缩包解压到服务工作目录并覆盖文件，
/// 支持按规则跳过不需要覆盖的文件（如 appsettings*.json、web.config 等）。
/// </summary>
public static class UpdateManager
{
    /// <summary>默认跳过规则（常见的运行时/配置文件，更新代码包时不应覆盖）。</summary>
    private static readonly string[] DefaultSkipPatterns =
    {
        // 环境配置：appsettings.json、appsettings.Development.json、
        // appsettings.Production.json 等一律跳过（线上配置不能被打包覆盖）
        "appsettings.json",
        "appsettings.*.json",
        "web.config",
        "app.config",
        "*.log",                   // 日志
        "*.txt",                   // 说明文档
        "services.json",           // 本程序的配置
        "connectionstrings.config",
        "*.pdb",                   // 调试符号（dotnet publish 会生成，不必覆盖）
        "*.rar",                   // 嵌套压缩包
        "*.zip",
        "*.bak",                   // 备份
        "*.old",
    };

    /// <summary>
    /// 预览：列出 zip 中每个条目将如何处理（覆盖/跳过/路径无效）。
    /// </summary>
    public static List<UpdatePreviewItem> Preview(string zipPath, ServiceConfig svc)
    {
        var items = new List<UpdatePreviewItem>();
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // 目录条目

            var relPath = NormalizeEntryPath(entry.FullName);
            if (relPath == null)
            {
                items.Add(new UpdatePreviewItem
                {
                    EntryPath = entry.FullName,
                    TargetPath = "",
                    Skipped = true,
                    Exists = false,
                    SkipReason = "非法路径（已忽略）",
                });
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(svc.WorkingDirectory, relPath));
            var (skip, reason) = ShouldSkip(relPath, target, svc);

            items.Add(new UpdatePreviewItem
            {
                EntryPath = entry.FullName,
                TargetPath = target,
                Skipped = skip,
                Exists = File.Exists(target),
                SkipReason = reason,
            });
        }
        return items;
    }

    /// <summary>执行更新：解压 zip 到服务目录，按规则跳过，返回结果。</summary>
    public static UpdateResult Apply(string zipPath, ServiceConfig svc)
    {
        var result = new UpdateResult();

        if (!Directory.Exists(svc.WorkingDirectory))
        {
            result.Failed++;
            result.Errors.Add($"工作目录不存在：{svc.WorkingDirectory}");
            return result;
        }

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;

            var relPath = NormalizeEntryPath(entry.FullName);
            if (relPath == null)
            {
                result.Failed++;
                result.Errors.Add($"非法路径，已跳过：{entry.FullName}");
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(svc.WorkingDirectory, relPath));
            var (skip, reason) = ShouldSkip(relPath, target, svc);

            if (skip)
            {
                result.Skipped++;
                result.SkippedFiles.Add($"{relPath}（{reason}）");
                continue;
            }

            try
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                // 解压（覆盖）
                entry.ExtractToFile(target, overwrite: true);
                result.Copied++;
                result.CopiedFiles.Add(relPath);
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{relPath}：{ex.Message}");
            }
        }

        return result;
    }

    /// <summary>
    /// 打包发布包：把源目录（如 dotnet publish 输出目录）按跳过规则打包为 zip。
    /// 常规打包沿用更新规则；远程前端包使用站点规则，保留 TXT、JSON 等资源。
    /// </summary>
    public static UpdateResult CreatePackage(string sourceDir, string zipPath, ServiceConfig? svc, bool forRemotePublish = false)
    {
        var result = new UpdateResult();

        if (!Directory.Exists(sourceDir))
        {
            result.Failed++;
            result.Errors.Add($"源目录不存在：{sourceDir}");
            return result;
        }

        try
        {
            // 避免把 zip 写到源目录内部造成递归
            var zipFull = Path.GetFullPath(zipPath);
            var srcFull = Path.GetFullPath(sourceDir).TrimEnd('\\', '/') + "\\";

            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (var file in forRemotePublish ? EnumeratePublishFiles(sourceDir) : Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(file);
                var relPath = full[srcFull.Length..].Replace('\\', '/');

                // 排除打包产物自身（zip/rar 源文件、日志、临时文件等）
                // svc 可能为 null（纯打包时没有服务配置），此时只用默认规则
                var (skip, reason) = ShouldSkip(relPath, full, svc ?? new ServiceConfig(), forRemotePublish);
                if (skip)
                {
                    result.Skipped++;
                    result.SkippedFiles.Add($"{relPath}（{reason}）");
                    continue;
                }

                // 排除目标 zip 文件本身（防止把生成的 zip 又打进 zip）
                if (string.Equals(full, zipFull, StringComparison.OrdinalIgnoreCase))
                {
                    result.Skipped++;
                    result.SkippedFiles.Add($"{relPath}（输出文件本身）");
                    continue;
                }

                try
                {
                    zip.CreateEntryFromFile(full, relPath);
                    result.Copied++;
                    result.CopiedFiles.Add(relPath);
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add($"{relPath}：{ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            result.Failed++;
            result.Errors.Add(ex.Message);
        }

        return result;
    }

    /// <summary>远程发布拒绝链接目录和文件，避免打包根目录以外的内容。</summary>
    private static IEnumerable<string> EnumeratePublishFiles(string sourceDir)
    {
        var pending = new Stack<string>();
        pending.Push(sourceDir);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"打包目录不能是符号链接或联接点：{directory}");
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"发布目录包含符号链接或联接点：{entry}");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                else yield return entry;
            }
        }
    }
    // ---------- 内部 ----------

    /// <summary>规范化 zip 条目路径，防止路径穿越（zip-slip）。返回 null 表示非法。</summary>
    private static string? NormalizeEntryPath(string entryFullName)
    {
        var normalized = entryFullName.Replace('\\', '/');
        // 去掉开头的 / 或 ./ 
        normalized = normalized.TrimStart('/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        if (string.IsNullOrWhiteSpace(normalized)) return null;
        if (normalized.Contains("../", StringComparison.Ordinal) ||
            normalized.StartsWith("../", StringComparison.Ordinal) ||
            normalized.Contains("..\\", StringComparison.Ordinal) ||
            Path.IsPathRooted(normalized))
        {
            return null; // 路径穿越，拒绝
        }

        return normalized;
    }

    /// <summary>公开的跳过判断（供 GitBuildManager 部署时复用同一套规则）。</summary>
    public static (bool Skip, string Reason) ShouldSkipForDeploy(string relPath, ServiceConfig svc)
        => ShouldSkip(relPath, Path.Combine(svc.WorkingDirectory, relPath), svc);

    /// <summary>判断某文件是否应跳过覆盖。</summary>
    private static (bool Skip, string Reason) ShouldSkip(string relPath, string targetPath, ServiceConfig svc, bool forRemotePublish = false)
    {
        var fileName = Path.GetFileName(relPath);
        var dir = Path.GetDirectoryName(relPath) ?? "";

        var patterns = new List<string>();
        if (svc.SkipDefaultConfigs)
            patterns.AddRange(forRemotePublish && svc.Publish?.Kind == PublishKind.StaticFiles
                ? new[] { "web.config", "*.log", "*.bak", "*.old" }
                : DefaultSkipPatterns);
        if (svc.UpdateSkipPatterns != null)
            patterns.AddRange(svc.UpdateSkipPatterns.Where(p => !string.IsNullOrWhiteSpace(p)));

        foreach (var pattern in patterns)
        {
            var p = pattern.Trim();
            if (p.Length == 0) continue;

            // 同时匹配文件名 和 相对路径（含子目录）
            if (FitsPattern(fileName, p) || FitsPattern(relPath, p))
                return (true, $"命中规则 {p}");
        }

        return (false, "");
    }

    /// <summary>通配符匹配：* 匹配任意字符（含 / 以支持多级目录），? 匹配单个字符。</summary>
    private static bool FitsPattern(string input, string pattern)
    {
        // 转成正则：* → .*，? → .
        var regex = "^" + Regex.Escape(pattern)
            .Replace(@"\*", ".*")
            .Replace(@"\?", ".") + "$";
        return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase);
    }
}
