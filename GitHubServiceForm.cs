using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

public sealed class GitHubServiceForm : Form
{
    private readonly GitHubAccountStore _store;
    private readonly ComboBox _account = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _repo = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _branch = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _workflow = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox _project = new() { PlaceholderText = "例如 src/Api/Api.csproj 或 web；仓库根目录填 ." };
    private readonly TextBox _input = new() { Text = "project_path" };
    private readonly TextBox _inputs = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Text = "{}" };
    private readonly TableLayoutPanel _table = GitHubUi.Table();
    private readonly CancellationTokenSource _cancel = new();
    private bool _busy;
    private bool _closeRequested;
    private bool _refreshingOptions;
    public GitHubPublishSettings? Result { get; private set; }

    public GitHubServiceForm(GitHubPublishSettings source, GitHubAccountStore? store = null)
    {
        _store = store ?? new();
        GitHubUi.Setup(this, "服务 GitHub 发布配置", new Size(850, 640));
        GitHubUi.Row(_table, "授权账号", _account);
        GitHubUi.Row(_table, "", Buttons(GitHubUi.Button("管理授权", () =>
        {
            var id = (_account.SelectedItem as GitHubAccount)?.Id;
            using var form = new GitHubAccountForm(_store); form.ShowDialog(this); ReloadAccounts(id);
        }), GitHubUi.Button("读取仓库", async () => await RunAsync(async api => SetItems(_repo, await api.RepositoriesAsync(Token(), _cancel.Token))))));
        GitHubUi.Row(_table, "仓库", _repo);
        GitHubUi.Row(_table, "", GitHubUi.Button("读取分支和工作流", async () => await RunAsync(async api =>
        {
            var token = Token(); var repo = _repo.Text.Trim();
            SetItems(_branch, await api.BranchesAsync(repo, token, _cancel.Token));
            SetItems(_workflow, (await api.WorkflowsAsync(repo, token, _cancel.Token)).Select(w => w.Path));
        })));
        GitHubUi.Row(_table, "固定发布分支", _branch);
        GitHubUi.Row(_table, "工作流文件", _workflow);
        GitHubUi.Row(_table, "项目文件 / 目录", _project);
        GitHubUi.Row(_table, "", GitHubUi.Button("浏览固定分支目录", () =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_branch.Text)) throw new InvalidOperationException("请先选择固定分支。");
                using var picker = new GitHubPathForm(_repo.Text.Trim(), _branch.Text.Trim(), Token());
                if (picker.ShowDialog(this) == DialogResult.OK) _project.Text = picker.SelectedPath;
            }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        GitHubUi.Row(_table, "项目路径参数名", _input);
        GitHubUi.Row(_table, "其他输入 JSON", _inputs, 100);
        GitHubUi.Row(_table, "说明", new Label { AutoSize = true, Text = "其他输入只填写非敏感参数；密钥应放在 GitHub Actions Secrets。\n工作流需支持 workflow_dispatch 并使用所选分支和项目路径，部署步骤由工作流负责。" });
        GitHubUi.Row(_table, "", Buttons(GitHubUi.Button("检查配置", async () => await RunAsync(async api =>
        {
            await api.ValidateAsync(Read(), Token(), _cancel.Token);
            MessageBox.Show(this, "账号、固定分支、工作流和项目路径检查通过。\n工作流的输入参数定义与部署步骤仍需在仓库中正确配置。", "GitHub");
        })), GitHubUi.Button("保存绑定", () =>
        {
            try { Result = Read(); DialogResult = DialogResult.OK; } catch (Exception ex) { GitHubUi.Error(this, ex); }
        }), GitHubUi.Button("清除绑定", () => { Result = new(); DialogResult = DialogResult.OK; })));
        Controls.Add(_table);
        ReloadAccounts(source.AccountId);
        _repo.Text = source.Repository; _branch.Text = source.Branch; _workflow.Text = source.Workflow;
        _project.Text = source.ProjectPath; _input.Text = source.ProjectInput; _inputs.Text = source.OtherInputsJson;
        _repo.TextChanged += (_, _) =>
        {
            if (_refreshingOptions) return;
            _branch.Items.Clear(); _branch.Text = ""; _workflow.Items.Clear(); _workflow.Text = ""; _project.Clear();
        };
        _branch.TextChanged += (_, _) => { if (!_refreshingOptions) _project.Clear(); };
        FormClosing += (_, e) => { if (_busy) { _closeRequested = true; _cancel.Cancel(); e.Cancel = true; } };
        FormClosed += (_, _) => _cancel.Dispose();
    }
    private static FlowLayoutPanel Buttons(params Button[] buttons)
    { var row = new FlowLayoutPanel { AutoSize = true }; row.Controls.AddRange(buttons); return row; }
    private void ReloadAccounts(string? id)
    {
        _account.Items.Clear(); _account.Items.AddRange(_store.Load().Cast<object>().ToArray());
        var match = _account.Items.Cast<GitHubAccount>().FirstOrDefault(a => a.Id == id);
        if (match != null) _account.SelectedItem = match;
        else if (string.IsNullOrEmpty(id) && _account.Items.Count == 1) _account.SelectedIndex = 0;
    }
    private string Token() => _store.Token((_account.SelectedItem as GitHubAccount)?.Id ?? "");
    private GitHubPublishSettings Read()
    {
        var result = new GitHubPublishSettings { AccountId = (_account.SelectedItem as GitHubAccount)?.Id ?? "", Repository = _repo.Text.Trim(),
            Branch = _branch.Text.Trim(), Workflow = _workflow.Text.Trim(), ProjectPath = _project.Text.Trim(), ProjectInput = _input.Text.Trim(), OtherInputsJson = _inputs.Text.Trim() };
        result.Validate(); return result;
    }
    private void SetItems(ComboBox box, IEnumerable<string> values)
    {
        var items = values.Cast<object>().ToArray();
        var current = box.Text;
        var wasRefreshing = _refreshingOptions;
        _refreshingOptions = true;
        box.BeginUpdate();
        try { box.Items.Clear(); box.Items.AddRange(items); box.Text = current; }
        finally { box.EndUpdate(); _refreshingOptions = wasRefreshing; }
    }
    private async Task RunAsync(Func<GitHubApiClient, Task> action)
    {
        if (_busy) return;
        _busy = true; _table.Enabled = false; UseWaitCursor = true;
        try { using var api = new GitHubApiClient(); await action(api); }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
        finally { _busy = false; _table.Enabled = true; UseWaitCursor = false; if (_closeRequested) Close(); }
    }
}

internal sealed class GitHubPathForm : Form
{
    private readonly string _repo, _branch, _token;
    private readonly ListBox _items = new() { Dock = DockStyle.Fill };
    private readonly Label _location = new() { Dock = DockStyle.Top, Height = 38 };
    private readonly CancellationTokenSource _cancel = new();
    private string _path = ".";
    private bool _busy;
    private bool _closeRequested;
    public string SelectedPath { get; private set; } = ".";
    public GitHubPathForm(string repo, string branch, string token)
    {
        _repo = repo; _branch = branch; _token = token;
        GitHubUi.Setup(this, "选择仓库项目文件或目录", new Size(680, 450));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        buttons.Controls.Add(GitHubUi.Button("上级目录", async () => await LoadAsync(_path.Contains('/') ? _path[.._path.LastIndexOf('/')] : ".")));
        buttons.Controls.Add(GitHubUi.Button("进入目录", async () => { if (_items.SelectedItem is GitHubContent c && c.Type == "dir") await LoadAsync(c.Path); }));
        buttons.Controls.Add(GitHubUi.Button("选择当前目录", () => { if (!_busy) { SelectedPath = _path; DialogResult = DialogResult.OK; } }));
        buttons.Controls.Add(GitHubUi.Button("选择选中项", () => { if (!_busy && _items.SelectedItem is GitHubContent c) { SelectedPath = c.Path; DialogResult = DialogResult.OK; } }));
        _items.DoubleClick += async (_, _) => { if (_items.SelectedItem is GitHubContent c && c.Type == "dir") await LoadAsync(c.Path); };
        Controls.Add(_items); Controls.Add(_location); Controls.Add(buttons);
        Shown += async (_, _) => await LoadAsync(".");
        FormClosing += (_, e) => { if (_busy) { _closeRequested = true; _cancel.Cancel(); e.Cancel = true; } };
        FormClosed += (_, _) => _cancel.Dispose();
    }
    private async Task LoadAsync(string path)
    {
        if (_busy) return;
        _busy = true; UseWaitCursor = true;
        try
        {
            using var api = new GitHubApiClient();
            var items = await api.ContentsAsync(_repo, _branch, path, _token, _cancel.Token);
            _items.Items.Clear(); _items.Items.AddRange(items.Cast<object>().ToArray());
            _path = path; _location.Text = _branch + " : " + path;
        }
        catch (Exception ex) { GitHubUi.Error(this, ex); }
        finally { _busy = false; UseWaitCursor = false; if (_closeRequested) Close(); }
    }
}
