using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

internal record LocalLogCursor(string Generation, long Offset, byte[] Prefix, byte[] Anchor)
{
    public int CodePage { get; init; }
    public byte[] Pending { get; init; } = Array.Empty<byte>();
    public bool SkipFirstLine { get; init; }
}
internal record LocalLogChunk(LocalLogCursor Cursor, long StartOffset, byte[] Data, long FileBytes,
    bool Reset = false, bool SkipFirstLine = false);
public record LocalLogSyncResult(long AddedBytes, bool HasMore, bool SourceReset);
public record LocalLogPage(string Text, int PageIndex, int PageCount, long TotalLines);

/// <summary>按服务器、服务、批次和本地采集日期保存不可变日志块；五天仅限制查询，不删除历史文件。</summary>
public sealed class LocalRuntimeLogStore
{
    private sealed record Entry(long Sequence, DateTimeOffset CollectedAt, RemoteLogBatch Batch, LocalLogChunk Chunk, string Text);
    private sealed record SegmentView(string Generation);
    private sealed record ChunkView(SegmentView Cursor);
    private sealed record TextView(DateTimeOffset CollectedAt, ChunkView Chunk, string Text);
    private sealed record BatchView(DateTimeOffset CollectedAt, RemoteLogBatch Batch);
    private readonly record struct Line(string Text, DateTimeOffset CollectedAt, string BatchId, string Generation, int Start = 0, int Length = -1)
    {
        public ReadOnlySpan<char> Content => Text.AsSpan(Start, Length < 0 ? Text.Length - Start : Length);
    }
    private readonly Func<DateTimeOffset> _clock;
    private readonly LocalRuntimeLogTextWriter _textWriter;
    public string RootDirectory { get; }
    /// <summary>已采集全文 TXT 的固定目录，与分页、搜索和近五天视图无关。</summary>
    public string TextLogDirectory => _textWriter.OutputDirectory;

    public LocalRuntimeLogStore(RemotePublishSettings settings, string? rootOverride = null, Func<DateTimeOffset>? clock = null)
        : this(settings, rootOverride, clock, null) { }

    /// <summary>显式指定缓存与全文目录；隔离调用未指定全文目录时，TXT 保存到缓存根目录下的 FullText。</summary>
    public LocalRuntimeLogStore(RemotePublishSettings settings, string? rootOverride, Func<DateTimeOffset>? clock, string? textRootOverride)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        var host = settings.Host.Trim().ToLowerInvariant();
        var serverKey = JsonSerializer.Serialize(new[] { host, settings.Port.ToString(CultureInfo.InvariantCulture), settings.Username, settings.HostKeyFingerprint });
        var serviceKey = JsonSerializer.Serialize(new[] { settings.RemoteDirectory.Replace('/', '\\').TrimEnd('\\').ToUpperInvariant(),
            settings.DllPath.Replace('/', '\\').ToUpperInvariant(), settings.SftpParentDirectory });
        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];
        static string Label(string value)
        {
            var safe = Regex.Replace(value, @"[^\p{L}\p{N}._-]", "_").Trim('.', '_');
            return safe.Length == 0 ? "logs" : safe[..Math.Min(48, safe.Length)];
        }
        var root = rootOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "RuntimeLogs");
        RootDirectory = Path.Combine(Path.GetFullPath(root), Label(host + "-" + settings.Port) + "-" + Hash(serverKey),
            Label(Path.GetFileNameWithoutExtension(settings.DllPath.Replace('/', '\\'))) + "-" + Hash(serviceKey));
        // 隔离缓存的调用方默认同时隔离 TXT，避免验证或便携调用写入真实用户文档。
        var textRoot = textRootOverride ?? (rootOverride != null ? Path.Combine(Path.GetFullPath(rootOverride), "FullText") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AdsAutomationLauncher", "完整日志"));
        _textWriter = new LocalRuntimeLogTextWriter(textRoot,
            host + "_" + Path.GetFileNameWithoutExtension(settings.DllPath.Replace('/', '\\')), serverKey + "\n" + serviceKey);
    }

    private static void Validate(string batchId, string channel)
    {
        if (!RemoteRuntimeLogReader.IsBatchId(batchId) || channel is not ("stdout" or "stderr"))
            throw new InvalidOperationException("本地日志批次或输出通道无效。");
    }

    private string BatchDirectory(string batchId)
    {
        Validate(batchId, "stdout");
        return Path.Combine(RootDirectory, batchId);
    }

    private static void CheckDirectory(string path, bool create = false)
    {
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("本地日志目录不能是链接：" + current.FullName);
        if (create) Directory.CreateDirectory(path);
    }

    private List<string> Files(string batchId, string channel, CancellationToken cancellationToken = default)
    {
        Validate(batchId, channel);
        var root = BatchDirectory(batchId);
        CheckDirectory(root);
        if (!Directory.Exists(root)) return new();
        var files = new List<string>();
        foreach (var date in Directory.EnumerateDirectories(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!DateOnly.TryParseExact(Path.GetFileName(date), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            var directory = Path.Combine(date, channel);
            CheckDirectory(directory);
            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Regex.IsMatch(Path.GetFileName(file), @"^\d{20}\.json$")) files.Add(file);
                }
        }
        return files.OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal).ToList();
    }

    private static T ReadCache<T>(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("日志缓存文件不能是链接。");
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024) throw new IOException("日志缓存块大小异常：" + path);
        return JsonSerializer.Deserialize<T>(stream) ?? throw new IOException("日志缓存块为空：" + path);
    }

    private static Entry Load(string path)
    {
        var entry = ReadCache<Entry>(path);
        if (entry.Chunk.Cursor.Offset != entry.Chunk.StartOffset + entry.Chunk.Data.LongLength || entry.Chunk.StartOffset < 0 ||
            entry.Chunk.Cursor.Anchor.Length > 64 || entry.Chunk.Cursor.Prefix.Length > 64 || entry.Chunk.Cursor.Pending.Length > 8)
            throw new IOException("日志缓存位置记录异常：" + path);
        return entry;
    }

    public List<RemoteLogBatch> ListBatches()
    {
        CheckDirectory(RootDirectory);
        if (!Directory.Exists(RootDirectory)) return new();
        var result = new List<RemoteLogBatch>();
        foreach (var directory in Directory.EnumerateDirectories(RootDirectory).OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
        {
            var id = Path.GetFileName(directory);
            if (!RemoteRuntimeLogReader.IsBatchId(id)) continue;
            var latest = new[] { Files(id, "stdout").LastOrDefault(), Files(id, "stderr").LastOrDefault() }
                .Where(file => file != null).Select(file => (Entry: ReadCache<BatchView>(file!), WrittenAt: File.GetLastWriteTimeUtc(file!)))
                .OrderByDescending(item => item.Entry.CollectedAt).ThenByDescending(item => item.WrittenAt).FirstOrDefault();
            if (latest.Entry != null) result.Add(latest.Entry.Batch);
        }
        return result;
    }

    /// <summary>只采集所选批次，每个输出流每次最多 256 KB；网络读取和本地查询互不持锁。</summary>
    public LocalLogSyncResult Sync(RemoteRuntimeLogReader reader, RemoteLogBatch batch)
        => Sync(batch, (channel, cursor) => reader.ReadIncrement(batch.Id, channel, cursor));

    internal LocalLogSyncResult Sync(RemoteLogBatch batch, Func<string, LocalLogCursor?, LocalLogChunk?> read, DateTimeOffset? collectedAt = null)
    {
        var directory = BatchDirectory(batch.Id);
        CheckDirectory(directory, true);
        // 同一批次的多个窗口/启动器实例串行提交，读取器不共享；查询只读已提交文件，不等待这个锁。
        using var gate = new FileStream(Path.Combine(directory, ".sync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        long added = 0;
        bool more = false, reset = false;
        var failures = new List<Exception>();
        foreach (var channel in new[] { "stdout", "stderr" })
        {
            try
            {
                var lastPath = Files(batch.Id, channel).LastOrDefault();
                var last = lastPath == null ? null : Load(lastPath);
                var chunk = read(channel, last?.Chunk.Cursor);
                if (chunk == null) continue;
                more |= chunk.Cursor.Offset < chunk.FileBytes;
                reset |= chunk.Reset;
                if (chunk.Data.Length == 0 && last != null && !chunk.Reset && last.Batch == batch) continue;
                var decoded = Decode(chunk, batch.CodePage);
                var captured = collectedAt ?? _clock();
                var entry = new Entry((last?.Sequence ?? 0) + 1, captured, batch, decoded.Chunk, decoded.Text);
                var destination = Path.Combine(directory, captured.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), channel);
                CheckDirectory(destination, true);
                var final = Path.Combine(destination, entry.Sequence.ToString("D20", CultureInfo.InvariantCulture) + ".json");
                var pending = final + "." + Guid.NewGuid().ToString("N") + ".pending";
                // 原始字节、解码尾片和下一次偏移作为同一个块提交。失败的 pending 保留，不作为已采集内容。
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, entry);
                    output.Flush(true);
                }
                File.Move(pending, final);
                added += chunk.Data.LongLength;
            }
            catch (Exception ex) { failures.Add(new IOException(channel + " 采集失败：" + ex.Message, ex)); }
            finally
            {
                // 没有新字节或远端读取失败时也补写，避免 JSON 已落盘而 TXT 永远遗漏。
                try { SaveTextLog(batch.Id, channel, directory); }
                catch (Exception ex) { failures.Add(new IOException(channel + " 完整日志 TXT 保存失败，已提交的 JSON 缓存保留：" + ex.Message, ex)); }
            }
        }
        if (failures.Count > 0) throw new IOException(string.Join("；", failures.Select(ex => ex.Message)), new AggregateException(failures));
        return new(added, more, reset);
    }

    /// <summary>从所有已提交缓存补写 TXT；可离线调用，其他窗口正在同步的批次由后续轮询续写。</summary>
    public void SaveTextLogs(CancellationToken cancellationToken = default)
    {
        CheckDirectory(RootDirectory);
        if (!Directory.Exists(RootDirectory)) return;
        var failures = new List<Exception>();
        foreach (var directory in Directory.EnumerateDirectories(RootDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchId = Path.GetFileName(directory);
            if (!RemoteRuntimeLogReader.IsBatchId(batchId)) continue;
            try
            {
                CheckDirectory(directory);
                FileStream gate;
                try { gate = new FileStream(Path.Combine(directory, ".sync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { continue; }
                using (gate)
                    foreach (var channel in new[] { "stdout", "stderr" })
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try { SaveTextLog(batchId, channel, directory); }
                        catch (Exception ex) { failures.Add(new IOException(batchId + " / " + channel + "：" + ex.Message, ex)); }
                    }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { failures.Add(new IOException(batchId + "：" + ex.Message, ex)); }
        }
        if (failures.Count > 0) throw new IOException("完整日志 TXT 补写失败，JSON 缓存保留：" + string.Join("；", failures.Select(ex => ex.Message)), new AggregateException(failures));
    }

    private void SaveTextLog(string batchId, string channel, string directory)
        => _textWriter.Sync(batchId, channel, directory, Files(batchId, channel), file =>
        {
            var entry = Load(file);
            return new RuntimeLogTextEntry(entry.Sequence, entry.Chunk.Cursor.Generation, entry.Text);
        });

    private static (LocalLogChunk Chunk, string Text) Decode(LocalLogChunk chunk, int fallbackCodePage)
    {
        var cursor = chunk.Cursor;
        var combined = new byte[cursor.Pending.Length + chunk.Data.Length];
        cursor.Pending.CopyTo(combined, 0);
        chunk.Data.CopyTo(combined, cursor.Pending.Length);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codePage = cursor.CodePage;
        var skipFirst = cursor.SkipFirstLine || chunk.SkipFirstLine;
        var start = 0;
        // 首次尾读从半行开始时，先按原始换行字节找完整行，不把半个 UTF-8 字符误判成 ANSI。
        if (skipFirst)
        {
            var newline = Array.IndexOf(combined, (byte)'\n');
            if (newline < 0) return (chunk with { Cursor = cursor with { Pending = Array.Empty<byte>(), SkipFirstLine = true } }, "");
            start = newline + 1;
            skipFirst = false;
        }
        string? text = null;
        var remaining = 0;
        bool TryDecode(int page)
        {
            var encoding = Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var decoder = encoding.GetDecoder();
            var chars = new char[encoding.GetMaxCharCount(combined.Length - start)];
            try
            {
                var count = decoder.GetChars(combined, start, combined.Length - start, chars, 0, flush: false);
                remaining = 0;
                try { decoder.GetChars(Array.Empty<byte>(), 0, 0, new char[16], 0, flush: true); }
                catch (DecoderFallbackException ex) { remaining = ex.BytesUnknown?.Length ?? 0; }
                if (remaining > 8) throw new IOException("日志编码尾片长度异常。");
                text = new string(chars, 0, count);
                return true;
            }
            catch (DecoderFallbackException) { return false; }
        }
        if (!TryDecode(codePage == 0 ? 65001 : codePage))
        {
            codePage = fallbackCodePage;
            if (!TryDecode(codePage)) throw new IOException("日志编码无法解码，本次未推进采集位置；请核对服务器日志编码。");
        }
        // 纯 ASCII 不锁定编码，允许后续首个中文块确认 UTF-8 或服务器 ANSI 编码。
        if (codePage == 0 && combined.AsSpan(start, combined.Length - start - remaining).ContainsAnyInRange((byte)128, byte.MaxValue)) codePage = 65001;
        if (chunk.StartOffset == 0) text = text!.TrimStart('\uFEFF');
        return (chunk with { Cursor = cursor with { Pending = remaining == 0 ? Array.Empty<byte>() : combined[^remaining..], CodePage = codePage, SkipFirstLine = skipFirst } }, text!);
    }

    /// <summary>按本地采集日期查询今天及前四天；-1 表示最后一页。关键字为忽略大小写的子串，与 error 条件同时满足。</summary>
    public LocalLogPage ReadPage(string? batchId, string channel, bool errorsOnly, int pageIndex = -1, int pageSize = 200,
        CancellationToken cancellationToken = default, string keyword = "")
    {
        if (channel is not ("stdout" or "stderr")) throw new ArgumentException("日志通道无效。", nameof(channel));
        if (pageSize is < 1 or > 1000 || pageIndex < -1) throw new ArgumentOutOfRangeException(nameof(pageSize));
        cancellationToken.ThrowIfCancellationRequested();
        var today = _clock().LocalDateTime.Date;
        CheckDirectory(RootDirectory);
        var ids = batchId == null
            ? (Directory.Exists(RootDirectory) ? Directory.EnumerateDirectories(RootDirectory)
                .Select(Path.GetFileName).Where(id => id != null && RemoteRuntimeLogReader.IsBatchId(id)).Cast<string>().ToArray() : Array.Empty<string>())
            : new[] { batchId };
        var readers = new List<IEnumerator<Line>>();
        var queue = new PriorityQueue<IEnumerator<Line>, (long Time, string Batch)>();
        var requested = new List<Line>();
        var lastPage = new List<Line>();
        long count = 0;
        try
        {
            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var iterator = Filter(Lines(id, channel, today.AddDays(-4), today, cancellationToken), errorsOnly, keyword.Trim(), cancellationToken).GetEnumerator();
                readers.Add(iterator);
                if (iterator.MoveNext()) queue.Enqueue(iterator, (iterator.Current.CollectedAt.UtcTicks, id));
            }
            while (queue.TryDequeue(out var iterator, out _))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (count % pageSize == 0) lastPage.Clear();
                lastPage.Add(iterator.Current);
                if (count / pageSize == pageIndex) requested.Add(iterator.Current);
                count++;
                if (iterator.MoveNext()) queue.Enqueue(iterator, (iterator.Current.CollectedAt.UtcTicks, iterator.Current.BatchId));
            }
        }
        finally { foreach (var iterator in readers) iterator.Dispose(); }
        var pages = (int)Math.Max(1, Math.Min(int.MaxValue, (count + pageSize - 1) / pageSize));
        var actual = pageIndex < 0 ? pages - 1 : Math.Min(pageIndex, pages - 1);
        var rows = actual == pageIndex ? requested : lastPage;
        var builder = new StringBuilder();
        foreach (var line in rows)
        {
            builder.Append('[').Append(line.CollectedAt.ToLocalTime().ToString("MM-dd HH:mm:ss")).Append(" · ")
                .Append(line.BatchId).Append("] ");
            if (line.Content.Length <= 8192) builder.Append(line.Content);
            else builder.Append(line.Content[..8192]).Append(" …（长行显示前 8192 字符，全文请点击“打开完整日志目录”查看 TXT）");
            builder.AppendLine();
        }
        return new(builder.ToString(), actual, pages, count);
    }

    private IEnumerable<Line> Lines(string batchId, string channel, DateTime from, DateTime to, CancellationToken token)
    {
        var files = Files(batchId, channel, token);
        bool InRange(string file)
        {
            var day = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file))!);
            return DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date >= from && date <= to;
        }
        var first = files.FindIndex(InRange);
        if (first < 0) yield break;
        var pending = new StringBuilder();
        string? generation = null;
        DateTimeOffset captured = default;
        bool visible = false;
        // 五天边界可能落在分多次采集的半行中，向前找到换行或当前段起点，不能只拼接上一个块。
        var begin = first;
        var firstGeneration = ReadCache<TextView>(files[first]).Chunk.Cursor.Generation;
        while (begin > 0)
        {
            token.ThrowIfCancellationRequested();
            var previous = ReadCache<TextView>(files[begin - 1]);
            if (previous.Chunk.Cursor.Generation != firstGeneration) break;
            begin--;
            if (previous.Text.Contains('\n')) break;
        }
        for (var index = begin; index < files.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = ReadCache<TextView>(files[index]);
            var currentVisible = InRange(files[index]);
            if (generation != entry.Chunk.Cursor.Generation)
            {
                if (pending.Length > 0 && visible) yield return new(pending.ToString().TrimEnd('\r'), captured, batchId, generation!);
                pending.Clear();
                generation = entry.Chunk.Cursor.Generation;
            }
            if (index < first)
            {
                var lastNewline = entry.Text.LastIndexOf('\n');
                if (lastNewline >= 0) pending.Clear();
                pending.Append(entry.Text.AsSpan(lastNewline + 1));
                continue;
            }
            var start = 0;
            for (var position = 0; position < entry.Text.Length; position++)
            {
                if (entry.Text[position] != '\n') continue;
                if (currentVisible)
                {
                    if (pending.Length == 0)
                    {
                        var size = position - start;
                        if (size > 0 && entry.Text[position - 1] == '\r') size--;
                        // 同一块内的完整行只保存文本切片，只有当前页和跨块半行需要实际构造字符串。
                        yield return new(entry.Text, entry.CollectedAt, batchId, generation, start, size);
                    }
                    else
                    {
                        pending.Append(entry.Text.AsSpan(start, position - start));
                        yield return new(pending.ToString().TrimEnd('\r'), entry.CollectedAt, batchId, generation);
                    }
                }
                pending.Clear();
                start = position + 1;
                token.ThrowIfCancellationRequested();
            }
            pending.Append(entry.Text.AsSpan(start));
            captured = entry.CollectedAt;
            visible = currentVisible;
        }
        if (pending.Length > 0 && visible) yield return new(pending.ToString().TrimEnd('\r'), captured, batchId, generation!);
    }

    private static IEnumerable<Line> Filter(IEnumerable<Line> source, bool errorsOnly, string keyword, CancellationToken token)
    {
        if (!errorsOnly && keyword.Length == 0)
        {
            foreach (var line in source) { token.ThrowIfCancellationRequested(); yield return line; }
            yield break;
        }
        if (!errorsOnly)
        {
            foreach (var line in source)
            {
                token.ThrowIfCancellationRequested();
                if (line.Content.Contains(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase)) yield return line;
            }
            yield break;
        }
        // 两行前文和二十行后文随命中显示，保留常见异常堆栈；上下文仍遵守五天范围。
        var previous = new Queue<(long Index, Line Line)>();
        long number = 0, emitted = -1, through = -1;
        string? generation = null;
        foreach (var line in source)
        {
            token.ThrowIfCancellationRequested();
            if (generation != line.Generation) { previous.Clear(); through = -1; generation = line.Generation; }
            var match = (!errorsOnly || line.Content.Contains("error".AsSpan(), StringComparison.OrdinalIgnoreCase)) &&
                (keyword.Length == 0 || line.Content.Contains(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase));
            if (match)
            {
                foreach (var item in previous)
                    if (item.Index > emitted) { yield return item.Line; emitted = item.Index; }
                through = number + 20;
            }
            if (number <= through && number > emitted) { yield return line; emitted = number; }
            previous.Enqueue((number, line));
            if (previous.Count > 2) previous.Dequeue();
            number++;
        }
    }
}
