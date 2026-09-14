using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

public record RemoteLogBatch(string Id, int ProcessId, string CreatedUtc, string StartedUtc, string LaunchError, int CodePage = 65001)
{
    public override string ToString()
        => (DateTimeOffset.TryParse(StartedUtc, out var started) ? started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : Id) +
           (ProcessId > 0 ? $"  ·  PID {ProcessId}" : "  ·  未启动") + (string.IsNullOrEmpty(LaunchError) ? "" : "  ·  启动失败");
}

public record RemoteLogText(string Text, long FileBytes, bool Truncated, string EncodingName = "UTF-8");
public record RemoteLogSnapshot(RemoteLogText Output, RemoteLogText Error);

/// <summary>仅按固定指纹连接 SFTP，读取所选 DLL 的启动记录，支持有界尾读与按字节增量续读；不会启动或停止程序。</summary>
public sealed class RemoteRuntimeLogReader : IDisposable
{
    internal const int TailBytes = 256 * 1024;
    private readonly RemotePublishSettings _settings;
    private RemotePublishManager.RemoteConnection? _connection;
    private readonly string _sftpRoot;
    private readonly HashSet<string> _checkedPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RemoteLogBatch> _batchCache = new(StringComparer.Ordinal);
    public string WindowsRoot { get; }

    public RemoteRuntimeLogReader(RemotePublishSettings settings)
    {
        _settings = settings.Copy();
        if (settings.Kind != PublishKind.DotNet) throw new InvalidOperationException("前端静态文件没有独立进程运行日志。");
        if (string.IsNullOrWhiteSpace(settings.HostKeyFingerprint)) throw new InvalidOperationException("请先在服务连接页测试并确认服务器指纹，再保存服务。");
        if (!RemotePublishManager.IsSafeRelativePath(settings.DllPath) || !settings.DllPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先配置目标 DLL。");
        if (!Regex.IsMatch(settings.RemoteDirectory, @"^[A-Za-z]:[\\/]") ||
            !RemotePublishManager.IsSafeRelativePath(settings.RemoteDirectory[3..].TrimEnd('\\', '/')))
            throw new InvalidOperationException("请先配置具体的服务器目标目录。");
        var target = Path.GetFullPath(settings.RemoteDirectory).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(target)!;
        var stage = "." + Path.GetFileName(target) + ".ads-publish";
        var key = DllKey(settings.DllPath);
        WindowsRoot = Path.Combine(parent, stage, "runtime", key);
        var sftpParent = string.IsNullOrWhiteSpace(settings.SftpParentDirectory)
            ? "/" + parent.Replace('\\', '/').TrimEnd('/') : settings.SftpParentDirectory.Replace('\\', '/').TrimEnd('/');
        _sftpRoot = $"{sftpParent}/{stage}/runtime/{key}";
    }

    internal static string DllKey(string dllPath)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dllPath.Replace('/', '\\').ToUpperInvariant())));

    private Renci.SshNet.SftpClient Client
    {
        get
        {
            if (_connection?.Sftp.IsConnected == true) return _connection.Sftp;
            Dispose();
            _connection = new RemotePublishManager.RemoteConnection(_settings, _ => false);
            _connection.Sftp.OperationTimeout = TimeSpan.FromSeconds(15);
            try { _connection.Sftp.Connect(); return _connection.Sftp; }
            catch { Dispose(); throw; }
        }
    }

    private void CheckPath(string path)
    {
        // 从父目录条目检查链接；GetAttributes 会先规范化路径，可能已经解析了链接。
        var absolute = path.StartsWith('/') ? path : Client.WorkingDirectory.TrimEnd('/') + "/" + path;
        var parts = absolute.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cursor = "/";
        var index = 0;
        // Windows SFTP 的 /C:/ 是磁盘锚点，不一定出现在 / 的目录列表中。
        if (parts.Length > 0 && Regex.IsMatch(parts[0], @"^[A-Za-z]:$")) { cursor += parts[0] + "/"; index = 1; }
        for (; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part is "." or "..") throw new InvalidOperationException("SFTP 日志映射不允许相对跳转。");
            var next = cursor.TrimEnd('/') + "/" + part;
            if (_checkedPaths.Contains(next)) { cursor = next; continue; }
            var entry = Client.ListDirectory(cursor).FirstOrDefault(item => item.Name == part);
            if (entry == null) return;
            if (entry.IsSymbolicLink)
                throw new InvalidOperationException("运行日志路径不能是符号链接：" + next);
            _checkedPaths.Add(next);
            cursor = next;
        }
    }

    public List<RemoteLogBatch> ListBatches()
    {
        _checkedPaths.Clear();
        CheckPath(_sftpRoot);
        if (!Client.Exists(_sftpRoot)) return new();
        var result = new List<RemoteLogBatch>();
        var entries = Client.ListDirectory(_sftpRoot).Where(f => f.IsDirectory && !f.IsSymbolicLink && IsBatchId(f.Name))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(100);
        foreach (var entry in entries)
        {
            if (_batchCache.TryGetValue(entry.Name, out var cached)) { result.Add(cached); continue; }
            var path = _sftpRoot + "/" + entry.Name + "/process.json";
            CheckPath(path);
            if (!Client.Exists(path)) continue;
            using var stream = Client.OpenRead(path);
            if (stream.Length > 16 * 1024) throw new InvalidOperationException("进程记录文件过大，已停止读取。");
            try
            {
                using var data = JsonDocument.Parse(stream);
                var value = data.RootElement;
                if (!value.GetProperty("DllPath").GetString()!.Replace('/', '\\').Equals(_settings.DllPath.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)) continue;
                var batch = new RemoteLogBatch(entry.Name, value.GetProperty("ProcessId").GetInt32(), value.GetProperty("CreatedUtc").GetString() ?? "",
                    value.GetProperty("StartedUtc").GetString() ?? "", value.GetProperty("LaunchError").GetString() ?? "",
                    value.TryGetProperty("CodePage", out var codePage) ? codePage.GetInt32() : 65001);
                result.Add(batch);
                // 启动后的记录不再改变；刚创建的批次暂不缓存，避免错过紧接着写入的启动错误。
                if (DateTimeOffset.TryParse(batch.StartedUtc, out var started) && started < DateTimeOffset.UtcNow.AddMinutes(-1))
                    _batchCache[entry.Name] = batch;
            }
            catch (JsonException) { /* 启动记录可能正在写入，下一次刷新重读。 */ }
        }
        return result;
    }

    internal static bool IsBatchId(string value) => Regex.IsMatch(value, @"^\d{8}-\d{9}-[a-f0-9]{32}$");

    public RemoteLogSnapshot Read(string batchId, int fallbackCodePage = 65001)
    {
        if (!IsBatchId(batchId)) throw new InvalidOperationException("启动批次无效。");
        _checkedPaths.Clear();
        return new(ReadFile(batchId, "stdout.log", fallbackCodePage), ReadFile(batchId, "stderr.log", fallbackCodePage));
    }

    private RemoteLogText ReadFile(string batchId, string fileName, int fallbackCodePage)
    {
        var path = _sftpRoot + "/" + batchId + "/" + fileName;
        CheckPath(path);
        if (!Client.Exists(path)) return new("", 0, false);
        using var stream = Client.OpenRead(path);
        return ReadTail(stream, fallbackCodePage);
    }

    internal LocalLogChunk? ReadIncrement(string batchId, string channel, LocalLogCursor? cursor)
    {
        if (!IsBatchId(batchId) || channel is not ("stdout" or "stderr"))
            throw new InvalidOperationException("日志批次或输出通道无效。");
        _checkedPaths.Clear();
        var path = _sftpRoot + "/" + batchId + "/" + channel + ".log";
        CheckPath(path);
        if (!Client.Exists(path)) return null;
        using var stream = Client.OpenRead(path);
        return ReadIncrement(stream, cursor);
    }

    /// <summary>首次取文件末尾，后续从已落盘的字节位置续读；边界样本变化时建立新段，保留本地旧段。</summary>
    internal static LocalLogChunk ReadIncrement(Stream stream, LocalLogCursor? cursor)
    {
        var length = stream.Length;
        byte[] ReadAt(long position, int count)
        {
            stream.Seek(position, SeekOrigin.Begin);
            var bytes = new byte[count];
            var read = 0;
            while (read < count)
            {
                var actual = stream.Read(bytes, read, count - read);
                if (actual == 0) throw new IOException("日志读取期间文件发生变化，请重新读取。");
                read += actual;
            }
            return bytes;
        }
        var reset = cursor != null && (length < cursor.Offset ||
            !ReadAt(0, cursor.Prefix.Length).AsSpan().SequenceEqual(cursor.Prefix) ||
            !ReadAt(cursor.Offset - cursor.Anchor.Length, cursor.Anchor.Length).AsSpan().SequenceEqual(cursor.Anchor));
        var start = reset ? 0 : cursor?.Offset ?? Math.Max(0, length - TailBytes);
        var count = (int)Math.Min(TailBytes, length - start);
        var data = ReadAt(start, count);
        var end = start + count;
        var next = new LocalLogCursor(reset || cursor == null ? Guid.NewGuid().ToString("N") : cursor.Generation,
            end, ReadAt(0, (int)Math.Min(64, end)), ReadAt(Math.Max(0, end - 64), (int)Math.Min(64, end)));
        if (cursor != null && !reset)
            next = next with { CodePage = cursor.CodePage, Pending = cursor.Pending, SkipFirstLine = cursor.SkipFirstLine };
        var overlap = Math.Min(data.Length, next.Anchor.Length);
        if (stream.Length < end || (overlap > 0 && !data.AsSpan(data.Length - overlap).SequenceEqual(next.Anchor.AsSpan(next.Anchor.Length - overlap))))
            throw new IOException("日志读取期间文件发生变化，本次内容未保存。");
        return new(next, start, data, length, reset, cursor == null && start > 0);
    }

    /// <summary>固定本次读取长度；跨 UTF-8 字符边界时跳过开头残片并等待末尾字符写完整。</summary>
    internal static RemoteLogText ReadTail(Stream stream, int fallbackCodePage = 65001)
    {
        var length = stream.Length;
        var start = Math.Max(0, length - TailBytes);
        stream.Seek(start, SeekOrigin.Begin);
        var bytes = new byte[(int)(length - start)];
        var count = 0;
        while (count < bytes.Length)
        {
            var read = stream.Read(bytes, count, bytes.Length - count);
            if (read == 0) break;
            count += read;
        }
        var lineStart = 0;
        if (start > 0)
        {
            var newline = Array.IndexOf(bytes, (byte)'\n', 0, count);
            if (newline >= 0) lineStart = newline + 1;
        }
        string Decode(Encoding encoding, int skip)
        {
            var chars = new char[encoding.GetMaxCharCount(count - skip)];
            var decoded = encoding.GetDecoder().GetChars(bytes, skip, count - skip, chars, 0, flush: false);
            return new string(chars, 0, decoded).TrimStart('\uFEFF');
        }
        var utf8Start = lineStart;
        if (start > 0 && lineStart == 0) while (utf8Start < count && (bytes[utf8Start] & 0xC0) == 0x80) utf8Start++;
        try { return new(Decode(new UTF8Encoding(false, true), utf8Start), length, start > 0); }
        catch (DecoderFallbackException)
        {
            // 无控制台程序可能使用服务器 ANSI 编码；保留原始字节，只在查看时选择解码。
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = Encoding.GetEncoding(fallbackCodePage);
            return new(Decode(encoding, lineStart), length, start > 0, encoding.WebName);
        }
    }

    public void Dispose() { _connection?.Dispose(); _connection = null; }
}
