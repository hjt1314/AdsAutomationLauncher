using System.Security.Cryptography;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

/// <summary>选择时的原文件与目标相对路径；长度和 SHA256 用于阻止预览后内容被静默替换。</summary>
public sealed record ScriptUpdateFile(string SourcePath, string RelativePath, long Length, string Sha256);

/// <summary>只读的文件选择快照，目录选择在更新前还会核对新增、缺失及重命名文件。</summary>
public sealed class ScriptUpdatePlan
{
    public string SourceDescription { get; }
    public IReadOnlyList<ScriptUpdateFile> Files { get; }
    internal string? FolderPath { get; }

    internal ScriptUpdatePlan(string description, IEnumerable<ScriptUpdateFile> files, string? folderPath = null)
    {
        SourceDescription = description;
        Files = Array.AsReadOnly(files.ToArray());
        FolderPath = folderPath;
    }
}

/// <summary>校验并上传所选文件；执行入口另在服务器读取独立配置，按确认顺序运行 SQL。</summary>
public static class RemoteScriptUpdateManager
{
    /// <summary>多个文件平铺到远端目录，按 Windows 不区分大小写规则拒绝重名，不自动包含相邻文件。</summary>
    public static ScriptUpdatePlan SelectFiles(IEnumerable<string> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var selected = new List<ScriptUpdateFile>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = NormalizePath(file);
            selected.Add(ReadFile(fullPath, Path.GetFileName(fullPath), cancellationToken));
        }
        ValidateEntries(selected);
        return new ScriptUpdatePlan($"已选择 {selected.Count} 个文件", OrderFiles(selected));
    }

    /// <summary>包含目录的全部文件并保留内部路径，不包含所选根目录名或空目录；拒绝链接。</summary>
    public static ScriptUpdatePlan SelectFolder(string folder, CancellationToken cancellationToken = default)
    {
        var root = NormalizePath(folder);
        var selected = EnumerateFiles(root, cancellationToken)
            .Select(file => ReadFile(file, Path.GetRelativePath(root, file).Replace('\\', '/'), cancellationToken))
            .ToList();
        ValidateEntries(selected);
        return new ScriptUpdatePlan(root, OrderFiles(selected), root);
    }

    /// <summary>
    /// 在独立目录复制并校验快照，再复用上传、备份与恢复。工作目录不能位于源目录内；
    /// 不修改原文件或保存连接配置，保留本次产物；结果待确认时不重试，也不标记成功。
    /// </summary>
    public static RemotePublishResult Update(ScriptUpdatePlan plan, RemotePublishSettings settings,
        string workDirectory, Func<string, bool> trustHost, Action<string> log)
    {
        var publishInvoked = false;
        try
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(trustHost);
            ArgumentNullException.ThrowIfNull(log);
            var publish = settings.Copy();
            var outputRoot = NormalizePath(workDirectory);
            ValidateOutputDirectory(plan, outputRoot);
            log("正在复核已选择的脚本文件，内容或目录清单变化时需要重新选择。");
            ValidateSnapshot(plan);

            var runDirectory = Path.Combine(outputRoot, "script-update-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") +
                "-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(runDirectory) || File.Exists(runDirectory))
                throw new IOException("脚本更新工作目录已存在，请重新开始本次更新。");
            var sourceDirectory = Path.Combine(runDirectory, "source");
            var packageDirectory = Path.Combine(runDirectory, "packages");
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(packageDirectory);
            AssertSafeAncestors(sourceDirectory, mustExist: true);
            AssertSafeAncestors(packageDirectory, mustExist: true);
            log("本次文件副本及发布包保留在：" + runDirectory);
            foreach (var file in plan.Files)
            {
                log("正在准备脚本文件：" + file.RelativePath);
                CopyVerified(file, sourceDirectory);
            }

            publish.Kind = PublishKind.StaticFiles;
            publish.BuildBeforePublish = false;
            publish.LocalDirectory = sourceDirectory;
            // 保存的连接可能来自后端服务；脚本更新不应继承应用启动、构建或健康检查行为。
            publish.FrontendBuildCommand = "";
            publish.DllPath = "";
            publish.Arguments = "";
            publish.HealthCheckUrl = "";
            publish.InitialProcessId = 0;
            publish.InitialProcessCreatedUtc = "";
            var service = new ServiceConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "SQL脚本更新",
                Publish = publish,
                SkipDefaultConfigs = false,
                UpdateSkipPatterns = new()
            };
            var errors = RemotePublishManager.Validate(service);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
            log($"已准备 {plan.Files.Count} 个文件；再次校验后上传，服务器会先备份待覆盖文件；当前阶段仅更新文件。");
            ValidateSnapshot(plan);
            ValidatePreparedFiles(plan, sourceDirectory);
            publishInvoked = true;
            var result = RemotePublishManager.Publish(service, packageDirectory, trustHost, log);
            if (result.Pending) result.Success = false;
            return result;
        }
        catch (Exception ex)
        {
            return new RemotePublishResult
            {
                Success = false,
                Pending = publishInvoked,
                Message = publishInvoked
                    ? "脚本更新结果待确认，请先核查服务器，不要重复上传：" + ex.Message
                    : "脚本更新未开始上传：" + ex.Message
            };
        }
    }

    /// <summary>
    /// 先检查服务器独立配置，再上传并执行本批次 payload 中明确选中的 SQL；
    /// 上传失败或待确认时不发送 SQL，执行结果未知时保留记录并禁止自动重试。
    /// </summary>
    public static RemoteSqlExecutionResult UpdateAndExecute(ScriptUpdatePlan plan,
        IReadOnlyList<string> orderedSqlPaths, RemotePublishSettings settings, string configurationPath,
        string workDirectory, Func<string, bool> trustHost, Action<string> log)
    {
        var executionInvoked = false;
        try
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(orderedSqlPaths);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(trustHost);
            ArgumentNullException.ThrowIfNull(log);
            var publish = settings.Copy();
            ValidateOutputDirectory(plan, NormalizePath(workDirectory));
            ValidateSnapshot(plan);
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relativePath in orderedSqlPaths)
            {
                if (string.IsNullOrWhiteSpace(relativePath) || !IsSafeRelativePath(relativePath) ||
                    !relativePath.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ||
                    !plan.Files.Any(file => file.RelativePath.Equals(relativePath, StringComparison.Ordinal)) ||
                    !selected.Add(relativePath.Replace('\\', '/')))
                    throw new InvalidOperationException("执行清单必须是所选文件中不重复的 SQL 文件，请重新核对执行顺序。");
            }
            if (selected.Count == 0) throw new InvalidOperationException("请至少勾选一个要执行的 SQL 文件。");
            var configuration = NormalizePath(configurationPath);
            var target = NormalizePath(publish.RemoteDirectory);
            if (target.StartsWith(@"\\", StringComparison.Ordinal) || configuration.StartsWith(@"\\", StringComparison.Ordinal) ||
                Path.GetDirectoryName(target) is not string parent)
                throw new InvalidOperationException("服务器目录和配置文件须使用带盘符的普通完整路径，目标不能是磁盘根目录。");
            var stage = Path.Combine(parent, "." + Path.GetFileName(target) + ".ads-publish");
            // 独立配置必须在整棵更新目录之外，防止文件包替换配置或其祖先目录。
            if (PathsOverlap(configuration, target) || PathsOverlap(configuration, stage))
                throw new InvalidOperationException("服务器独立配置文件必须放在脚本更新目录及其暂存目录之外，避免上传覆盖连接配置。");
            if (RemoteSqlExecutionManager.LoadPending(workDirectory).Count > 0)
                throw new InvalidOperationException("存在 SQL 执行结果待确认的记录，请先查询原任务或核查后解除限制。");

            var preflight = RemoteSqlExecutionManager.Preflight(publish, configuration, trustHost, log);
            if (!preflight.Success || preflight.Pending) return preflight;
            if (preflight.ConfigurationHash.Length != 64 || !preflight.ConfigurationHash.All(Uri.IsHexDigit) ||
                string.IsNullOrWhiteSpace(preflight.HostKeyFingerprint))
                throw new InvalidOperationException("服务器预检未返回有效的配置校验值或主机指纹，本次未上传或执行 SQL。");
            publish.HostKeyFingerprint = preflight.HostKeyFingerprint;
            var upload = Update(plan, publish, workDirectory, trustHost, log);
            if (!upload.Success || upload.Pending)
                return new RemoteSqlExecutionResult
                {
                    Success = false, Pending = upload.Pending, RemoteRunDirectory = upload.RemoteRunDirectory,
                    Message = (upload.Pending ? "文件更新结果待确认；本次尚未发送 SQL 执行请求。" : "文件更新失败；本次未执行 SQL。") + upload.Message,
                    Files = orderedSqlPaths.Select(path => new RemoteSqlExecutionFileResult
                        { RelativePath = path, State = "NotStarted", Message = "未发送 SQL 执行请求" }).ToList()
                };
            log("文件更新已确认成功，开始执行本批次已校验的 SQL 副本。");
            executionInvoked = true;
            return RemoteSqlExecutionManager.Execute(plan, orderedSqlPaths, publish, upload.RemoteRunDirectory,
                configuration, workDirectory, trustHost, log, preflight.ConfigurationHash);
        }
        catch (Exception ex)
        {
            return new RemoteSqlExecutionResult
            {
                Success = false, Pending = executionInvoked,
                Message = executionInvoked
                    ? "SQL 执行结果待确认，请查询原任务，勿重复执行：" + ex.Message
                    : "本次未发送 SQL 执行请求：" + ex.Message
            };
        }
    }

    private static bool PathsOverlap(string first, string second)
        => first.Equals(second, StringComparison.OrdinalIgnoreCase) || IsInside(first, second) || IsInside(second, first);
    private static IEnumerable<ScriptUpdateFile> OrderFiles(IEnumerable<ScriptUpdateFile> files)
        => files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal);

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new InvalidOperationException("请选择普通完整文件路径，不能使用相对路径或设备路径。");
        var root = Path.GetPathRoot(path)!;
        var relative = path[root.Length..].TrimEnd('\\', '/');
        if ((relative.Length > 0 && !IsSafeRelativePath(relative)) ||
            (root.StartsWith(@"\\", StringComparison.Ordinal) && !IsSafeRelativePath(root.Trim('\\', '/'))))
            throw new InvalidOperationException("文件路径包含不安全的名称或目录段：" + path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsSafeRelativePath(string path)
        => RemotePublishManager.IsSafeRelativePath(path) && !path.Split('\\', '/').Any(part =>
            part.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (part.Length >= 4 && (part.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && "¹²³".Contains(part[3]) &&
                (part.Length == 4 || part[4] == '.')));

    private static void AssertSafeAncestors(string path, bool mustExist)
    {
        var current = path;
        var isFirst = true;
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("脚本路径或其上级目录不能是符号链接或联接点：" + current);
                if (!isFirst && (attributes & FileAttributes.Directory) == 0)
                    throw new IOException("脚本路径的上级不是目录：" + current);
            }
            catch (FileNotFoundException) when (!mustExist) { }
            catch (DirectoryNotFoundException) when (!mustExist) { }
            current = Path.GetDirectoryName(current);
            isFirst = false;
        }
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        AssertSafeAncestors(root, mustExist: true);
        if ((File.GetAttributes(root) & FileAttributes.Directory) == 0)
            throw new IOException("请选择存在的脚本文件夹：" + root);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            AssertSafeAncestors(directory, mustExist: true);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullPath = NormalizePath(entry);
                if (!IsInside(fullPath, root) || !IsSafeRelativePath(Path.GetRelativePath(root, fullPath)))
                    throw new IOException("脚本路径超出所选目录或名称无效：" + fullPath);
                var attributes = File.GetAttributes(fullPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("脚本文件夹包含符号链接或联接点：" + fullPath);
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(fullPath);
                else yield return fullPath;
            }
        }
    }

    private static ScriptUpdateFile ReadFile(string path, string relativePath, CancellationToken cancellationToken)
    {
        AssertSafeAncestors(path, mustExist: true);
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new IOException("所选项目不是普通文件：" + path);
        if (!IsSafeRelativePath(relativePath)) throw new IOException("脚本相对路径无效：" + relativePath);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new ScriptUpdateFile(path, relativePath, stream.Length, HashStream(stream, cancellationToken));
    }

    private static string HashStream(Stream stream, CancellationToken cancellationToken = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void ValidateEntries(IReadOnlyCollection<ScriptUpdateFile> files)
    {
        if (files.Count == 0) throw new InvalidOperationException("没有可更新的文件，请选择脚本文件或非空文件夹。");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (!IsSafeRelativePath(file.RelativePath)) throw new IOException("脚本相对路径无效：" + file.RelativePath);
            if (!paths.Add(file.RelativePath.Replace('\\', '/')))
                throw new IOException("多个文件在服务器上的名称相同（不区分大小写），请重新选择：" + file.RelativePath);
        }
        foreach (var path in paths)
        {
            for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
                if (paths.Contains(path[..index])) throw new IOException("脚本文件与目录路径冲突：" + path);
        }
    }

    private static void ValidateSnapshot(ScriptUpdatePlan plan)
    {
        ValidateEntries(plan.Files.ToArray());
        if (plan.FolderPath != null)
        {
            var current = EnumerateFiles(plan.FolderPath, default).ToList();
            if (current.Count != plan.Files.Count || !current.ToHashSet(StringComparer.Ordinal).SetEquals(plan.Files.Select(file => file.SourcePath)))
                throw new IOException("脚本文件夹清单已变化，请重新选择后再更新。");
        }
        foreach (var expected in plan.Files)
        {
            var source = NormalizePath(expected.SourcePath);
            var relative = plan.FolderPath == null ? Path.GetFileName(source)
                : Path.GetRelativePath(plan.FolderPath, source).Replace('\\', '/');
            if (!string.Equals(relative, expected.RelativePath, StringComparison.Ordinal) ||
                (plan.FolderPath != null && !IsInside(source, plan.FolderPath)))
                throw new IOException("脚本路径已变化，请重新选择：" + expected.RelativePath);
            var current = ReadFile(source, relative, default);
            AssertMatches(expected, current.Length, current.Sha256);
        }
    }

    private static void ValidateOutputDirectory(ScriptUpdatePlan plan, string outputRoot)
    {
        AssertSafeAncestors(outputRoot, mustExist: false);
        if (File.Exists(outputRoot)) throw new IOException("脚本更新工作目录不能是文件。");
        var sourceRoots = plan.FolderPath == null
            ? plan.Files.Select(file => Path.GetDirectoryName(NormalizePath(file.SourcePath))!)
            : new[] { plan.FolderPath };
        if (sourceRoots.Any(root => outputRoot.Equals(root, StringComparison.OrdinalIgnoreCase) || IsInside(outputRoot, root)))
            throw new IOException("脚本更新工作目录不能位于所选源目录内，请选择其他目录。");
    }

    private static bool IsInside(string path, string root)
        => path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static void CopyVerified(ScriptUpdateFile file, string sourceDirectory)
    {
        AssertSafeAncestors(file.SourcePath, mustExist: true);
        var destination = Path.GetFullPath(Path.Combine(sourceDirectory, file.RelativePath));
        if (!IsInside(destination, sourceDirectory)) throw new IOException("脚本目标路径超出工作目录。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        AssertSafeAncestors(destination, mustExist: false);
        // 同一个只读句柄保持到复制完成，防止预检与复制之间被写入或替换。
        using var input = new FileStream(file.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        AssertMatches(file, input.Length, HashStream(input));
        input.Position = 0;
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        input.CopyTo(output);
        output.Flush();
        output.Position = 0;
        AssertMatches(file, output.Length, HashStream(output));
    }

    private static void ValidatePreparedFiles(ScriptUpdatePlan plan, string sourceDirectory)
    {
        var prepared = EnumerateFiles(sourceDirectory, default)
            .Select(path => ReadFile(path, Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'), default)).ToList();
        ValidateEntries(prepared);
        var byPath = prepared.ToDictionary(file => file.RelativePath, StringComparer.OrdinalIgnoreCase);
        if (prepared.Count != plan.Files.Count) throw new IOException("本次脚本副本清单已变化，请重新开始更新。");
        foreach (var file in plan.Files)
        {
            if (!byPath.TryGetValue(file.RelativePath, out var current))
                throw new IOException("本次脚本副本缺失，请重新开始更新：" + file.RelativePath);
            AssertMatches(file, current.Length, current.Sha256);
        }
    }

    private static void AssertMatches(ScriptUpdateFile expected, long length, string sha256)
    {
        if (expected.Length != length || !expected.Sha256.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("脚本文件内容已变化，请重新选择后再更新：" + expected.RelativePath);
    }
}
