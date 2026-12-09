using System.Security.Cryptography;
using System.Text;

namespace AdsAutomationLauncher.Services;

public sealed record GitHubAppSettings(string ClientId = "", string ProtectedClientSecret = "", int CallbackPort = 43821)
{
    public string CallbackUrl => $"http://127.0.0.1:{CallbackPort}/github/callback";
}

/// <summary>自用 App 的本机设置；密钥不写入代码或服务配置。</summary>
public sealed class GitHubAppSettingsStore
{
    private readonly GitHubLocalFiles _files;
    public GitHubAppSettingsStore(string? root = null) => _files = new(root);
    private sealed record Preferences(string LastClientId, List<GitHubAppSettings> Apps);

    public GitHubAppSettings Load(string? clientId = null)
    {
        var all = _files.Read<Preferences>("app-auth.json");
        return all?.Apps.FirstOrDefault(a => a.ClientId == (clientId ?? all.LastClientId)) ?? new(clientId ?? "");
    }
    public GitHubAppSettings Save(string clientId, string secret, int port)
    {
        clientId = clientId.Trim();
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-')))
            throw new InvalidOperationException("请填写有效的 GitHub App Client ID。");
        if (port is < 1024 or > 65535) throw new InvalidOperationException("回调端口应在 1024–65535 之间。");
        using var access = _files.Lock();
        var preferences = _files.ReadUnlocked<Preferences>("app-auth.json") ?? new("", new());
        var previous = preferences.Apps.FirstOrDefault(a => a.ClientId == clientId);
        var encrypted = previous?.ProtectedClientSecret ?? "";
        if (!string.IsNullOrWhiteSpace(secret))
            encrypted = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret.Trim()), null, DataProtectionScope.CurrentUser));
        if (encrypted.Length == 0) throw new InvalidOperationException("首次配置该 App 时请填写 Client Secret；请勿填写 App 私钥或个人访问令牌。");
        var settings = new GitHubAppSettings(clientId, encrypted, port);
        preferences.Apps.RemoveAll(a => a.ClientId == clientId); preferences.Apps.Add(settings);
        _files.WriteUnlocked("app-auth.json", preferences with { LastClientId = clientId });
        return settings;
    }
    public string Secret(string clientId)
    {
        var settings = Load(clientId);
        if (string.IsNullOrEmpty(settings.ProtectedClientSecret)) throw new InvalidOperationException("请先配置当前 App 的 Client Secret。");
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(settings.ProtectedClientSecret), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        { throw new InvalidOperationException("无法解密 App 密钥，请在当前 Windows 用户下重新配置。"); }
    }
    public void Forget(string clientId)
    {
        using var access = _files.Lock();
        var preferences = _files.ReadUnlocked<Preferences>("app-auth.json") ?? new("", new());
        preferences.Apps.RemoveAll(a => a.ClientId == clientId);
        _files.WriteUnlocked("app-auth.json", preferences with { LastClientId = preferences.LastClientId == clientId ? "" : preferences.LastClientId });
    }
}
