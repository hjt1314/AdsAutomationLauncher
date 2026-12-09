using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AdsAutomationLauncher.Models;

namespace AdsAutomationLauncher.Services;

public sealed class GitHubApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public GitHubApiException(HttpStatusCode status) : base($"GitHub 请求失败（{(int)status}）。请检查授权是否过期、App 安装范围、Actions 权限，以及工作流的 workflow_dispatch 和必填参数。") => StatusCode = status;
}

public sealed record GitHubDeviceCode(string DeviceCode, string UserCode, int ExpiresIn, int Interval);
public sealed record GitHubToken(string AccessToken, int? ExpiresIn);
public sealed record GitHubWorkflow(long Id, string Name, string Path, string State)
{
    public override string ToString() => Name + " · " + Path;
}
public sealed record GitHubContent(string Name, string Path, string Type)
{
    public override string ToString() => (Type == "dir" ? "[目录] " : "[文件] ") + Name;
}

/// <summary>仅访问固定 GitHub 主机，不跟随重定向、不重试发布请求、不输出响应中的凭据。</summary>
public sealed class GitHubApiClient : IDisposable
{
    private readonly HttpClient _http;
    public GitHubApiClient(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AdsAutomationLauncher/1.0");
    }
    public void Dispose() => _http.Dispose();
    private static string E(string value) => Uri.EscapeDataString(value);
    private static string Repo(string repository)
    {
        var parts = repository.Split('/');
        if (parts.Length != 2 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains('\\')))
            throw new InvalidOperationException("仓库格式应为 owner/repository。");
        return "repos/" + E(parts[0]) + "/" + E(parts[1]);
    }
    private static string Contents(string repository, string path, string branch) => Repo(repository) + "/contents/" +
        (path == "." ? "" : string.Join("/", path.Split('/').Select(E))) + "?ref=" + E(branch);
    public static string ActionsUrl(GitHubPublishSettings binding, long? runId = null) =>
        "https://github.com/" + Repo(binding.Repository)[6..] + "/actions" + (runId.HasValue ? "/runs/" + runId.Value : "");

    private async Task<JsonElement> OAuthAsync(string endpoint, Dictionary<string, string> fields, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://github.com/" + endpoint) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) throw new GitHubApiException(response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        return json.RootElement.Clone();
    }
    public async Task<GitHubDeviceCode> StartAuthorizationAsync(string clientId, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(clientId)) throw new InvalidOperationException("请先填写 GitHub App 的 Client ID。");
        var json = await OAuthAsync("login/device/code", new() { ["client_id"] = clientId }, cancel);
        if (json.TryGetProperty("error", out _)) throw new InvalidOperationException("无法发起授权，请检查 Client ID，并在 GitHub App 中启用 Device flow。");
        return new(json.GetProperty("device_code").GetString()!, json.GetProperty("user_code").GetString()!,
            json.GetProperty("expires_in").GetInt32(), json.TryGetProperty("interval", out var interval) ? Math.Max(1, interval.GetInt32()) : 5);
    }
    public async Task<GitHubToken> ExchangeAuthorizationCodeAsync(string clientId, string secret, string code, string callback, string verifier, CancellationToken cancel)
    {
        var json = await OAuthAsync("login/oauth/access_token", new()
        {
            ["client_id"] = clientId, ["client_secret"] = secret, ["code"] = code,
            ["redirect_uri"] = callback, ["code_verifier"] = verifier
        }, cancel);
        if (json.TryGetProperty("error", out var error))
            throw new InvalidOperationException(error.GetString() switch
            {
                "incorrect_client_credentials" => "GitHub App 的 Client ID 或 Client Secret 不正确，请检查本机 App 配置。",
                "redirect_uri_mismatch" => "回调地址不匹配，请将本机显示的 Callback URL 原样填写到 GitHub App 设置中。",
                "bad_verification_code" => "本次授权码已失效或已使用，请重新点击网页授权。",
                _ => "GitHub 未能完成网页授权，请核对 App 配置后重新发起。"
            });
        if (!json.TryGetProperty("access_token", out var token) || string.IsNullOrWhiteSpace(token.GetString()))
            throw new InvalidOperationException("GitHub 未返回有效授权令牌，请重新发起授权。");
        return new(token.GetString()!, json.TryGetProperty("expires_in", out var lifetime) ? lifetime.GetInt32() : null);
    }
    public async Task<GitHubToken> WaitAuthorizationAsync(string clientId, GitHubDeviceCode code, CancellationToken cancel)
    {
        var expires = DateTimeOffset.UtcNow.AddSeconds(code.ExpiresIn);
        var interval = code.Interval;
        while (DateTimeOffset.UtcNow < expires)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cancel);
            if (DateTimeOffset.UtcNow >= expires) break;
            var json = await OAuthAsync("login/oauth/access_token", new()
            {
                ["client_id"] = clientId, ["device_code"] = code.DeviceCode, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            }, cancel);
            if (json.TryGetProperty("access_token", out var token))
                return new(token.GetString()!, json.TryGetProperty("expires_in", out var lifetime) ? lifetime.GetInt32() : null);
            var error = json.TryGetProperty("error", out var e) ? e.GetString() : "unknown";
            if (error == "authorization_pending") continue;
            if (error == "slow_down") { interval = Math.Max(interval + 5, json.TryGetProperty("interval", out var next) ? next.GetInt32() : 0); continue; }
            throw new InvalidOperationException(error switch
            {
                "access_denied" => "已拒绝 GitHub 授权。", "expired_token" => "授权码已过期，请重新发起授权。",
                "device_flow_disabled" => "请在 GitHub App 设置中启用 Device flow。", _ => "GitHub 授权未完成，请检查 App 配置后重试。"
            });
        }
        throw new InvalidOperationException("授权码已过期，请重新发起授权。");
    }
    private async Task<JsonElement> ApiAsync(string path, string token, CancellationToken cancel, object? body = null)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, "https://api.github.com/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) throw new GitHubApiException(response.StatusCode);
        var content = await response.Content.ReadAsStringAsync(cancel);
        if (string.IsNullOrWhiteSpace(content)) return default;
        using var json = JsonDocument.Parse(content);
        return json.RootElement.Clone();
    }
    public async Task<string> LoginAsync(string token, CancellationToken cancel) => (await ApiAsync("user", token, cancel)).GetProperty("login").GetString()!;
    private async Task<List<JsonElement>> PagesAsync(string path, string? array, string token, CancellationToken cancel)
    {
        var items = new List<JsonElement>();
        for (var page = 1; ; page++)
        {
            var result = await ApiAsync(path + (path.Contains('?') ? "&" : "?") + "per_page=100&page=" + page, token, cancel);
            var batch = (array == null ? result : result.GetProperty(array)).EnumerateArray().ToArray();
            items.AddRange(batch);
            if (batch.Length < 100) return items;
        }
    }
    public async Task<List<string>> RepositoriesAsync(string token, CancellationToken cancel)
    {
        var repositories = new List<string>();
        foreach (var installation in await PagesAsync("user/installations", "installations", token, cancel))
            foreach (var repo in await PagesAsync("user/installations/" + installation.GetProperty("id").GetInt64() + "/repositories", "repositories", token, cancel))
                repositories.Add(repo.GetProperty("full_name").GetString()!);
        return repositories.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r).ToList();
    }
    public async Task<List<string>> BranchesAsync(string repo, string token, CancellationToken cancel) =>
        (await PagesAsync(Repo(repo) + "/branches", null, token, cancel)).Select(b => b.GetProperty("name").GetString()!).ToList();
    public async Task<List<GitHubWorkflow>> WorkflowsAsync(string repo, string token, CancellationToken cancel) =>
        (await PagesAsync(Repo(repo) + "/actions/workflows", "workflows", token, cancel)).Select(w => new GitHubWorkflow(
            w.GetProperty("id").GetInt64(), w.GetProperty("name").GetString()!, w.GetProperty("path").GetString()!, w.GetProperty("state").GetString()!)).Where(w => w.State == "active").ToList();
    public async Task<List<GitHubContent>> ContentsAsync(string repo, string branch, string path, string token, CancellationToken cancel)
    {
        GitHubPublishSettings.ValidatePath(path, true);
        var result = await ApiAsync(Contents(repo, path, branch), token, cancel);
        if (result.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("该路径不是目录。");
        return result.EnumerateArray().Select(c => new GitHubContent(c.GetProperty("name").GetString()!, c.GetProperty("path").GetString()!, c.GetProperty("type").GetString()!))
            .Where(c => c.Type is "dir" or "file").OrderBy(c => c.Type != "dir").ThenBy(c => c.Name).ToList();
    }
    public async Task ValidateAsync(GitHubPublishSettings binding, string token, CancellationToken cancel)
    {
        binding.Validate();
        var repo = Repo(binding.Repository);
        var branch = await ApiAsync(repo + "/git/ref/heads/" + E(binding.Branch), token, cancel);
        if (branch.GetProperty("ref").GetString() != "refs/heads/" + binding.Branch) throw new InvalidOperationException("固定分支不存在。");
        // dispatch 的 ref 同时接受分支和标签；拒绝同名标签，避免歧义。
        try
        {
            _ = await ApiAsync(repo + "/git/ref/tags/" + E(binding.Branch), token, cancel);
            throw new InvalidOperationException("存在与发布分支同名的标签，请使用没有同名标签的固定分支。");
        }
        catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        var workflow = await ApiAsync(repo + "/actions/workflows/" + E(binding.Workflow.Split('/')[^1]), token, cancel);
        if (workflow.GetProperty("path").GetString() != binding.Workflow || workflow.GetProperty("state").GetString() != "active")
            throw new InvalidOperationException("工作流不存在、路径不匹配或已停用。");
        var metadata = await ApiAsync(repo, token, cancel);
        foreach (var reference in new[] { metadata.GetProperty("default_branch").GetString()!, binding.Branch }.Distinct())
        {
            var file = await ApiAsync(Contents(binding.Repository, binding.Workflow, reference), token, cancel);
            if (file.GetProperty("type").GetString() != "file") throw new InvalidOperationException("默认分支与发布分支均须包含所选工作流文件。");
        }
        var project = await ApiAsync(Contents(binding.Repository, binding.ProjectPath, binding.Branch), token, cancel);
        if (project.ValueKind != JsonValueKind.Array && (!project.TryGetProperty("type", out var type) || type.GetString() != "file"))
            throw new InvalidOperationException("项目路径须为固定分支内的文件或目录。");
    }
    public async Task<GitHubRunRecord> DispatchAsync(GitHubRunRecord record, string token, GitHubRunStore store, CancellationToken cancel)
    {
        // 调用方必须先 Begin 持久化，断电或响应丢失也不会被当成可重试任务。
        record = store.Claim(record);
        GitHubRunRecord updated;
        try
        {
            var result = await ApiAsync(Repo(record.Binding.Repository) + "/actions/workflows/" + E(record.Binding.Workflow.Split('/')[^1]) + "/dispatches", token, cancel,
                new { @ref = record.Binding.Branch, inputs = record.Binding.Inputs() });
            long? runId = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("workflow_run_id", out var id) && id.TryGetInt64(out var parsed) && parsed > 0 ? parsed : null;
            updated = record with { RunId = runId, State = runId.HasValue ? "queued" : "unknown" };
        }
        catch (GitHubApiException ex) when ((int)ex.StatusCode is >= 400 and < 500 && (int)ex.StatusCode is not (408 or 429))
        { updated = record with { State = "rejected", Conclusion = ex.Message }; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or GitHubApiException)
        { updated = record with { State = "unknown", Conclusion = "响应未确认；请在 GitHub 核查，勿重复触发。" }; }
        store.Update(updated);
        return updated;
    }
    public async Task<GitHubRunRecord> RefreshAsync(GitHubRunRecord record, long runId, string token, CancellationToken cancel)
    {
        if (runId <= 0) throw new InvalidOperationException("请输入有效的运行 ID。");
        var result = await ApiAsync(Repo(record.Binding.Repository) + "/actions/runs/" + runId, token, cancel);
        var path = result.GetProperty("path").GetString()?.Split('@')[0];
        if (result.GetProperty("id").GetInt64() != runId || result.GetProperty("event").GetString() != "workflow_dispatch" ||
            result.GetProperty("head_branch").GetString() != record.Binding.Branch || path != record.Binding.Workflow ||
            !result.GetProperty("repository").GetProperty("full_name").GetString()!.Equals(record.Binding.Repository, StringComparison.OrdinalIgnoreCase) ||
            result.GetProperty("created_at").GetDateTimeOffset() < record.SentAt.AddMinutes(-2))
            throw new InvalidOperationException("运行与本次仓库、分支、工作流或请求时间不匹配，不能关联。");
        return record with { RunId = runId, State = result.GetProperty("status").GetString()!,
            Conclusion = result.GetProperty("conclusion").GetString() ?? "", HeadSha = result.GetProperty("head_sha").GetString() ?? "" };
    }
}
