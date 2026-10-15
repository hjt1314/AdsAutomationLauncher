using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace AdsAutomationLauncher.Services;

/// <summary>仅在发布尚未开始远端操作时，缓解明确的 SSH 握手限流。</summary>
internal static class SshStartupRetry
{
    private static readonly int[] Delays = [30, 60, 120];

    internal static T Connect<T>(Func<T> create, Action<T> connect, Action<string> log,
        Action<TimeSpan>? wait = null, Func<int>? jitterMilliseconds = null) where T : IDisposable
    {
        wait ??= Thread.Sleep;
        jitterMilliseconds ??= () => Random.Shared.Next(0, 3001);
        for (var retry = 0; ; retry++)
        {
            var connection = create();
            try
            {
                connect(connection);
                if (retry > 0) log("SSH / SFTP 自动重连成功，继续当前发布任务。");
                return connection;
            }
            catch (Exception error)
            {
                // SFTP 握手失败时 SSH 可能已经连接；先释放整组连接，等待期间不占用会话。
                connection.Dispose();
                if (!IsMaxStartups(error)) throw;
                if (retry == Delays.Length)
                {
                    log("SSH 连接限流仍未解除，自动重连 3 次后停止；请稍后手动重试发布。");
                    throw;
                }
                var delay = TimeSpan.FromMilliseconds(Delays[retry] * 1000 + Math.Clamp(jitterMilliseconds(), 0, 3000));
                log($"服务器 SSH 连接限流（MaxStartups），将在 {delay.TotalSeconds:0.0} 秒后自动重连（第 {retry + 1}/3 次）；尚未开始本阶段的远端操作。");
                wait(delay);
            }
        }
    }

    internal static bool IsMaxStartups(Exception error)
    {
        if (error is not SshConnectionException { DisconnectReason: DisconnectReason.ProtocolError }) return false;
        var message = error.Message;
        if (message.Trim().Equals("Exceeded MaxStartups", StringComparison.OrdinalIgnoreCase)) return true;
        if (message.Length > 8192 || !message.StartsWith("The server response does not contain an SSH identification string:", StringComparison.Ordinal)) return false;

        // SSH.NET 2025.1 把握手前收到的响应放进 PacketDump，ASCII 列会把 MaxStartups 拆成两行。
        var bytes = new List<byte>();
        foreach (Match line in Regex.Matches(message, @"(?m)^[ \t]*(?<offset>[0-9A-Fa-f]{8})[ \t]+(?<bytes>(?:[0-9A-Fa-f]{2}[ \t]+){1,16})"))
        {
            if (Convert.ToInt32(line.Groups["offset"].Value, 16) != bytes.Count) return false;
            foreach (var value in line.Groups["bytes"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                bytes.Add(Convert.ToByte(value, 16));
            if (bytes.Count > 256) return false;
        }
        return Encoding.ASCII.GetString(bytes.ToArray()).Trim().Equals("Exceeded MaxStartups", StringComparison.OrdinalIgnoreCase);
    }
}
