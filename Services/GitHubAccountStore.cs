using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AdsAutomationLauncher.Services;

public sealed record GitHubAccount(string Id, string Login, string ClientId, string ProtectedToken, DateTimeOffset? ExpiresAt)
{
    public override string ToString() => Login + " · " + ClientId;
}

/// <summary>凭据只写入用户目录，按当前 Windows 用户加密；不修改既有 SFTP 加密逻辑。</summary>
public sealed class GitHubAccountStore
{
    private readonly GitHubLocalFiles _files;
    public GitHubAccountStore(string? root = null) { _files = new(root); }
    public List<GitHubAccount> Load() => _files.Read<List<GitHubAccount>>("accounts.json") ?? new();
    public GitHubAccount Save(string login, string clientId, string token, DateTimeOffset? expiresAt)
    {
        using var access = _files.Lock();
        var accounts = _files.ReadUnlocked<List<GitHubAccount>>("accounts.json") ?? new();
        var previous = accounts.FirstOrDefault(a => a.Login.Equals(login, StringComparison.OrdinalIgnoreCase) && a.ClientId == clientId);
        var protectedToken = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
        var accountId = previous?.Id ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId + ":" + login.ToLowerInvariant())));
        var account = new GitHubAccount(accountId, login, clientId, protectedToken, expiresAt);
        accounts.RemoveAll(a => a.Id == account.Id); accounts.Add(account);
        _files.WriteUnlocked("accounts.json", accounts);
        return account;
    }
    public void Forget(string id)
    {
        using var access = _files.Lock();
        var accounts = _files.ReadUnlocked<List<GitHubAccount>>("accounts.json") ?? new();
        accounts.RemoveAll(a => a.Id == id); _files.WriteUnlocked("accounts.json", accounts);
    }
    public string Token(string id)
    {
        var account = Load().SingleOrDefault(a => a.Id == id) ?? throw new InvalidOperationException("授权账号不存在，请重新授权并选择账号。");
        if (account.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30)) throw new InvalidOperationException("GitHub 授权已过期，请使用原 Client ID 重新授权。");
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(account.ProtectedToken), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { throw new InvalidOperationException("无法解密 GitHub 授权，请在当前 Windows 用户下重新授权。"); }
    }
}

internal sealed class GitHubLocalFiles
{
    private readonly string _root;
    public GitHubLocalFiles(string? root) => _root = Path.GetFullPath(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdsAutomationLauncher", "GitHub"));
    private string PathFor(string name)
    {
        if (name != Path.GetFileName(name)) throw new IOException("GitHub 记录路径无效。");
        for (var d = new DirectoryInfo(_root); d != null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("GitHub 记录目录不能为链接。");
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("GitHub 记录文件不能为链接。");
        return path;
    }
    public FileStream Lock() => new(PathFor("state.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    public T? Read<T>(string name) { using var access = Lock(); return ReadUnlocked<T>(name); }
    public T? ReadUnlocked<T>(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) return default;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? throw new IOException("GitHub 本地记录为空，请核查原文件。"); }
        catch (JsonException) { throw new IOException("GitHub 本地记录损坏，原文件已保留；请核查后继续。"); }
    }
    public void WriteUnlocked<T>(string name, T value)
    {
        var pending = PathFor(name + ".pending");
        File.WriteAllText(pending, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(pending, PathFor(name), true);
    }
}
