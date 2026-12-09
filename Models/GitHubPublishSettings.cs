using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdsAutomationLauncher.Models;

/// <summary>仅保存服务绑定；GitHub 凭据独立加密存放，不随服务导出。</summary>
public sealed class GitHubPublishSettings
{
    public string AccountId { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Workflow { get; set; } = "";
    public string ProjectPath { get; set; } = "";
    public string ProjectInput { get; set; } = "project_path";
    public string OtherInputsJson { get; set; } = "{}";
    public GitHubPublishSettings Copy() => (GitHubPublishSettings)MemberwiseClone();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(AccountId);

    public static void ValidatePath(string path, bool rootAllowed = false)
    {
        if (rootAllowed && path == ".") return;
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl) ||
            path.Split('/').Any(p => p.Length == 0 || p is "." or ".."))
            throw new InvalidOperationException("仓库路径须为相对路径，使用 / 分隔，不能包含 ..；仓库根目录填写 .。");
    }

    public Dictionary<string, JsonElement> Inputs()
    {
        if (!Regex.IsMatch(ProjectInput, @"^[A-Za-z_][A-Za-z0-9_-]*$")) throw new InvalidOperationException("请填写工作流中接收项目路径的输入参数名。");
        using var document = JsonDocument.Parse(OtherInputsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("其他参数必须是 JSON 对象。");
        var inputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in document.RootElement.EnumerateObject())
        {
            if (!Regex.IsMatch(p.Name, @"^[A-Za-z_][A-Za-z0-9_-]*$") ||
                p.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) || !inputs.TryAdd(p.Name, p.Value.Clone()))
                throw new InvalidOperationException("其他参数名不能重复，值只支持字符串、数字或布尔值。");
        }
        if (!inputs.TryAdd(ProjectInput, JsonSerializer.SerializeToElement(ProjectPath))) throw new InvalidOperationException("其他参数中不能重复填写项目路径参数。");
        if (inputs.Count > 25) throw new InvalidOperationException("工作流输入参数最多 25 个。");
        return inputs;
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(AccountId)) throw new InvalidOperationException("请选择 GitHub 授权账号。");
        if (!Regex.IsMatch(Repository, @"^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+$") || Repository.Split('/')[1] is "." or "..")
            throw new InvalidOperationException("仓库格式为 owner/repository。");
        if (string.IsNullOrWhiteSpace(Branch) || Branch.StartsWith("refs/", StringComparison.Ordinal) || Branch.Any(char.IsControl))
            throw new InvalidOperationException("请选择固定发布分支，填写分支名而非标签或 refs 路径。");
        ValidatePath(Workflow);
        if (!Workflow.StartsWith(".github/workflows/", StringComparison.Ordinal) || Workflow.Split('/').Length != 3 ||
            !(Workflow.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || Workflow.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请选择 .github/workflows/ 下的 YAML 工作流。");
        ValidatePath(ProjectPath, true);
        _ = Inputs();
    }
}
