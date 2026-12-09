using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AdsAutomationLauncher.Services;

/// <summary>只在授权期间监听 IPv4 回环地址，无 URL ACL、管理员权限或防火墙配置变更。</summary>
public static class GitHubLoopbackAuthorization
{
    private static string RandomValue() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static async Task<GitHubToken> AuthorizeAsync(GitHubAppSettings settings, string secret, GitHubApiClient api,
        Action<string> openBrowser, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(settings.ClientId) || string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("请先完成自用 GitHub App 配置。");
        if (settings.CallbackPort is < 1024 or > 65535) throw new InvalidOperationException("本机回调端口无效，请重新配置。");
        var state = RandomValue(); var verifier = RandomValue();
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var listener = new TcpListener(IPAddress.Loopback, settings.CallbackPort) { ExclusiveAddressUse = true };
        try { listener.Start(8); }
        catch (SocketException) { throw new InvalidOperationException($"无法监听本机端口 {settings.CallbackPort}，可能已被占用。请关闭占用程序，或更换端口并同步修改 GitHub Callback URL。"); }
        try
        {
            var url = "https://github.com/login/oauth/authorize?client_id=" + Uri.EscapeDataString(settings.ClientId) +
                "&redirect_uri=" + Uri.EscapeDataString(settings.CallbackUrl) + "&state=" + state + "&code_challenge=" + challenge + "&code_challenge_method=S256";
            cancel.ThrowIfCancellationRequested();
            openBrowser(url);
            var code = await ReceiveCodeAsync(listener, settings, state, timeout.Token).ConfigureAwait(false);
            listener.Stop();
            return await api.ExchangeAuthorizationCodeAsync(settings.ClientId, secret, code, settings.CallbackUrl, verifier, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new InvalidOperationException("网页授权等待已超时，请重新发起授权。若页面提示回调不匹配，请核对 GitHub App 的 Callback URL。"); }
        finally { listener.Stop(); }
    }

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, GitHubAppSettings settings, string expectedState, CancellationToken cancel)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel).ConfigureAwait(false);
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            var stream = client.GetStream();
            string? code = null;
            bool denied = false;
            try
            {
                // 仅接收一个有界 GET 请求；不接受正文、代理绝对 URL 或长连接。
                var bytes = new byte[8192]; var count = 0; var end = -1;
                while (count < bytes.Length && end < 0)
                {
                    var received = await stream.ReadAsync(bytes.AsMemory(count), requestTimeout.Token).ConfigureAwait(false);
                    if (received == 0) break;
                    count += received;
                    for (var i = 3; i < count; i++)
                        if (bytes[i - 3] == 13 && bytes[i - 2] == 10 && bytes[i - 1] == 13 && bytes[i] == 10) { end = i + 1; break; }
                }
                if (end < 0) continue;
                var lines = Encoding.ASCII.GetString(bytes, 0, end).Split("\r\n");
                var first = lines[0].Split(' ');
                var hosts = lines.Where(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (first.Length != 3 || first[0] != "GET" || first[2] != "HTTP/1.1" || hosts.Length != 1 ||
                    hosts[0][5..].Trim() != $"127.0.0.1:{settings.CallbackPort}" || !first[1].StartsWith("/github/callback?", StringComparison.Ordinal) ||
                    lines.Any(l => l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)))
                { await ReplyAsync(stream, false, requestTimeout.Token).ConfigureAwait(false); continue; }
                var query = new Dictionary<string, string>(StringComparer.Ordinal);
                bool valid = true;
                foreach (var pair in first[1][(first[1].IndexOf('?') + 1)..].Split('&'))
                {
                    var parts = pair.Split('=', 2);
                    if (parts.Length != 2 || !query.TryAdd(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1].Replace('+', ' ')))) { valid = false; break; }
                }
                if (!valid || !query.TryGetValue("state", out var state) ||
                    !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedState), Encoding.UTF8.GetBytes(state)))
                { await ReplyAsync(stream, false, requestTimeout.Token).ConfigureAwait(false); continue; }
                denied = query.ContainsKey("error");
                if (!denied && query.TryGetValue("code", out var value) && value.Length is > 0 and <= 512 && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl)) code = value;
                // 浏览器只显示固定文字，不回显 code、state、错误描述或令牌。
                await ReplyAsync(stream, denied || code != null, requestTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or UriFormatException) { }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
            cancel.ThrowIfCancellationRequested();
            if (denied) throw new InvalidOperationException("GitHub 网页授权被拒绝或未完成，请重新发起授权。");
            if (code != null) return code;
        }
    }

    private static async Task ReplyAsync(NetworkStream stream, bool accepted, CancellationToken cancel)
    {
        var body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"zh-CN\"><meta charset=\"utf-8\"><title>GitHub 授权</title><body><h2>" +
            (accepted ? "已收到授权结果" : "未识别的授权回调") + "</h2><p>请返回 Ads Automation 启动器查看授权状态，可以关闭此页面。</p></body></html>");
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {(accepted ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers, cancel).ConfigureAwait(false);
        await stream.WriteAsync(body, cancel).ConfigureAwait(false);
    }
}
