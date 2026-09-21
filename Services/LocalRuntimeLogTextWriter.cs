using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdsAutomationLauncher.Services;

internal record RuntimeLogTextEntry(long Sequence, string Generation, string Text);

/// <summary>将已提交缓存连续写入 UTF-8 TXT；调用方须持有同一批次的采集锁。</summary>
internal sealed class LocalRuntimeLogTextWriter
{
    private sealed record OutputState(string Generation, string FileName, long Bytes, string TailHash);
    private sealed record Checkpoint(long Revision, string Identity, long Sequence, List<OutputState> Outputs);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _sourceLabel;
    private readonly string _sourceIdentity;

    public string OutputDirectory { get; }

    public LocalRuntimeLogTextWriter(string outputRoot, string sourceLabel, string sourceIdentity)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) throw new ArgumentException("完整日志 TXT 保存目录不能为空。", nameof(outputRoot));
        OutputDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputRoot));
        _sourceLabel = Label(sourceLabel, 48);
        _sourceIdentity = sourceIdentity;
    }

    /// <summary>补写所有尚未确认的缓存块；已写尾部先校验后补齐，失败时保留 TXT 和检查点。</summary>
    /// <param name="cacheFiles">已提交缓存文件，按二十位序号升序排列；不包含 pending 文件。</param>
    /// <param name="stateDirectory">当前批次的本地缓存目录，检查点与 TXT 内容分别保存。</param>
    public void Sync(string batchId, string channel, string stateDirectory, IReadOnlyList<string> cacheFiles,
        Func<string, RuntimeLogTextEntry> load)
    {
        if (string.IsNullOrWhiteSpace(batchId) || channel is not ("stdout" or "stderr"))
            throw new ArgumentException("完整日志 TXT 批次或输出通道无效。");
        var identity = Hash(JsonSerializer.Serialize(new[] { OutputDirectory.ToUpperInvariant(), _sourceIdentity, batchId, channel }));
        var checkpointDirectory = Path.Combine(Path.GetFullPath(stateDirectory), ".txt-state", identity[..24]);
        CheckDirectory(OutputDirectory, true);
        CheckDirectory(checkpointDirectory, true);
        var checkpoint = ReadCheckpoint(checkpointDirectory, identity, batchId, channel);
        var revision = checkpoint?.Revision ?? 0;
        var sequence = checkpoint?.Sequence ?? 0;
        var outputs = checkpoint?.Outputs.ToDictionary(item => item.Generation, StringComparer.Ordinal)
            ?? new Dictionary<string, OutputState>(StringComparer.Ordinal);
        long previousSequence = 0;
        foreach (var file in cacheFiles)
        {
            var fileSequence = CacheSequence(file);
            if (fileSequence != previousSequence + 1) throw new IOException("完整日志 TXT 缓存序号不连续，已保留现有文件。");
            previousSequence = fileSequence;
        }
        if (sequence > previousSequence) throw new IOException("完整日志 TXT 所需缓存缺失，已保留现有文件。");

        // TXT 被移走时重放缓存；仍存在的文件按字节核对，不覆盖用户保留的内容。
        var rebuild = outputs.Values.Any(item => !File.Exists(Path.Combine(OutputDirectory, item.FileName)));
        if (rebuild) { sequence = 0; outputs.Clear(); }
        else
            foreach (var output in outputs.Values)
                ValidateCommittedOutput(output);

        var changed = rebuild;
        foreach (var file in cacheFiles)
        {
            var fileSequence = CacheSequence(file);
            if (fileSequence <= sequence) continue;
            var entry = load(file);
            if (entry.Sequence != fileSequence || string.IsNullOrWhiteSpace(entry.Generation) || entry.Text == null)
                throw new IOException("完整日志 TXT 缓存内容与序号不一致，已保留现有文件。");
            var state = outputs.TryGetValue(entry.Generation, out var existing)
                ? existing : new OutputState(entry.Generation, FileName(batchId, channel, entry.Generation), 0, "");
            outputs[entry.Generation] = Append(state, entry.Text);
            sequence = entry.Sequence;
            changed = true;
        }
        foreach (var output in outputs.Values)
        {
            var path = Path.Combine(OutputDirectory, output.FileName);
            CheckFile(path);
            if (new FileInfo(path).Length != output.Bytes)
                throw new IOException("完整日志 TXT 含有无法对应缓存的额外内容，已保留原文件：" + path);
        }
        if (changed)
            SaveCheckpoint(checkpointDirectory, new Checkpoint(checked(revision + 1), identity, sequence, outputs.Values.ToList()));
    }

    private Checkpoint? ReadCheckpoint(string directory, string identity, string batchId, string channel)
    {
        var path = Directory.EnumerateFiles(directory, "*.json")
            .Where(file => Regex.IsMatch(Path.GetFileName(file), @"^\d{20}\.json$"))
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal).LastOrDefault();
        if (path == null) return null;
        CheckFile(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024) throw new IOException("完整日志 TXT 检查点大小异常，已保留原文件。");
        var checkpoint = JsonSerializer.Deserialize<Checkpoint>(stream)
            ?? throw new IOException("完整日志 TXT 检查点为空，已保留原文件。");
        if (checkpoint.Identity != identity || checkpoint.Revision != CacheSequence(path) || checkpoint.Sequence < 0 || checkpoint.Outputs == null)
            throw new IOException("完整日志 TXT 检查点身份或进度异常，已保留原文件。");
        var generations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in checkpoint.Outputs)
            if (output == null || string.IsNullOrWhiteSpace(output.Generation) || !generations.Add(output.Generation) || output.Bytes < 0 ||
                output.FileName != FileName(batchId, channel, output.Generation) ||
                !Regex.IsMatch(output.TailHash ?? "", "^[0-9A-F]{64}$"))
                throw new IOException("完整日志 TXT 检查点文件信息异常，已保留原文件。");
        if (checkpoint.Sequence > 0 && checkpoint.Outputs.Count == 0)
            throw new IOException("完整日志 TXT 检查点缺少文件信息，已保留原文件。");
        return checkpoint;
    }

    private void ValidateCommittedOutput(OutputState state)
    {
        var path = Path.Combine(OutputDirectory, state.FileName);
        CheckFile(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < state.Bytes || TailHash(stream, state.Bytes) != state.TailHash)
            throw new IOException("完整日志 TXT 已有内容发生变化，已保留原文件：" + path);
    }

    private OutputState Append(OutputState state, string text)
    {
        var path = Path.Combine(OutputDirectory, state.FileName);
        CheckFile(path);
        var bytes = Utf8.GetBytes(text);
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length < state.Bytes)
            throw new IOException("完整日志 TXT 已有内容短于保存进度，已保留原文件：" + path);
        var present = (int)Math.Min(bytes.Length, stream.Length - state.Bytes);
        stream.Position = state.Bytes;
        if (present > 0)
        {
            var tail = new byte[present];
            stream.ReadExactly(tail);
            if (!tail.AsSpan().SequenceEqual(bytes.AsSpan(0, present)))
                throw new IOException("完整日志 TXT 未确认尾部与缓存不一致，已保留原文件：" + path);
        }
        // 进程可能在 TXT 写入后、检查点落盘前退出；匹配的尾部只确认，不再次追加。
        if (present < bytes.Length)
        {
            stream.Position = checked(state.Bytes + present);
            stream.Write(bytes, present, bytes.Length - present);
            stream.Flush(true);
        }
        var length = checked(state.Bytes + bytes.Length);
        return state with { Bytes = length, TailHash = TailHash(stream, length) };
    }

    private static string TailHash(FileStream stream, long position)
    {
        var count = (int)Math.Min(64, position);
        var tail = new byte[count];
        stream.Position = position - count;
        stream.ReadExactly(tail);
        return Convert.ToHexString(SHA256.HashData(tail));
    }

    private static void SaveCheckpoint(string directory, Checkpoint checkpoint)
    {
        var path = Path.Combine(directory, checkpoint.Revision.ToString("D20", CultureInfo.InvariantCulture) + ".json");
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".pending";
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, checkpoint);
            stream.Flush(true);
        }
        // 每次新增检查点，失败 pending 和旧版本均保留，避免恢复时依赖被覆盖的进度。
        File.Move(pending, path);
    }

    private string FileName(string batchId, string channel, string generation)
    {
        var key = Hash(JsonSerializer.Serialize(new[] { _sourceIdentity, batchId, generation, channel }));
        return $"{_sourceLabel}-{Label(batchId, 48)}-{Label(generation, 36)}-{channel}-{key[..24]}.txt";
    }

    private static string Label(string value, int length)
    {
        var safe = Regex.Replace(value ?? "", @"[^\p{L}\p{N}._-]", "_").Trim('.', '_');
        return safe.Length == 0 ? "logs" : safe[..Math.Min(length, safe.Length)];
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(value)));

    private static long CacheSequence(string path)
    {
        var name = Path.GetFileName(path);
        if (!Regex.IsMatch(name, @"^\d{20}\.json$") ||
            !long.TryParse(name.AsSpan(0, 20), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) || sequence <= 0)
            throw new IOException("完整日志 TXT 缓存或检查点文件名无效。");
        return sequence;
    }

    private static void CheckDirectory(string path, bool create)
    {
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("完整日志 TXT 目录不能是链接：" + current.FullName);
        if (create) Directory.CreateDirectory(path);
    }

    private static void CheckFile(string path)
    {
        CheckDirectory(Path.GetDirectoryName(path)!, false);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("完整日志 TXT 文件不能是链接：" + path);
    }
}
