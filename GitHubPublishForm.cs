using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

public sealed class GitHubPublishForm : Form
{
    private readonly string _serviceId, _serviceName;
    private readonly bool _allServices;
    private readonly GitHubPublishSettings _binding;
    private readonly GitHubAccountStore _accounts;
    private readonly GitHubRunStore _runs;
    private readonly Func<bool> _localBusy;
    private readonly ComboBox _history = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _status = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _runId = new() { PlaceholderText = "GitHub 运行页面 /actions/runs/ 后的数字" };
    private readonly TableLayoutPanel _table = GitHubUi.Table();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15000 };
    private readonly CancellationTokenSource _cancel = new();
    private bool _busy;
    private bool _closeRequested;

    public GitHubPublishForm(ServiceConfig? service, Func<bool>? localBusy = null, GitHubAccountStore? accounts = null, GitHubRunStore? runs = null)
    {
        _allServices = service == null;
        _serviceId = service?.Id ?? ""; _serviceName = service?.Name ?? "所有服务"; _binding = service?.GitHub?.Copy() ?? new();
        _accounts = accounts ?? new(); _runs = runs ?? new(); _localBusy = localBusy ?? (() => false);
        GitHubUi.Setup(this, _allServices ? "GitHub 任务 · 所有服务" : "GitHub 发布 · " + _serviceName, new Size(860, 590));
        GitHubUi.Row(_table, "发布配置", new TextBox { Multiline = true, ReadOnly = true, Text =
            _allServices ? "可查询所有 GitHub 任务，包括服务删除或重新导入前的记录。\r\n请先核对原服务、仓库、分支和项目，再查询或人工确认任务结果。"
                : $"仓库：{_binding.Repository}\r\n固定分支：{_binding.Branch}\r\n工作流：{_binding.Workflow}\r\n项目：{_binding.ProjectPath}" }, 105);
        if (!_allServices) GitHubUi.Row(_table, "", GitHubUi.Button("触发 GitHub 发布", async () => await ExecuteAsync(DispatchAsync)));
        GitHubUi.Row(_table, "任务记录", _history);
        GitHubUi.Row(_table, "状态 / 提交版本", _status, 155);
        var row = new FlowLayoutPanel { AutoSize = true };
        row.Controls.Add(GitHubUi.Button("刷新状态", async () => await ExecuteAsync(RefreshAsync)));
        row.Controls.Add(GitHubUi.Button("打开 GitHub 日志", () =>
        {
            try
            {
                var record = Selected(); GitHubUi.Open(GitHubApiClient.ActionsUrl(record.Binding, record.RunId));
            }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        GitHubUi.Row(_table, "", row);
        GitHubUi.Row(_table, "关联运行 ID", _runId);
        var recovery = new FlowLayoutPanel { AutoSize = true };
        recovery.Controls.Add(GitHubUi.Button("核查后关联运行", async () => await ExecuteAsync(async () =>
        {
            var record = Selected();
            if (record.RunId.HasValue || !record.Pending) throw new InvalidOperationException("仅可为结果待确认的任务关联运行。");
            if (!long.TryParse(_runId.Text.Trim(), out var runId)) throw new InvalidOperationException("请输入数字运行 ID。");
            if (MessageBox.Show(this, "请先在 GitHub 核对触发时间、项目路径及其他输入，确认此运行由本次请求触发。\n接口只能核验仓库、分支、工作流和时间，不能读取本次输入参数。确定关联？", "核对运行", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            using var api = new GitHubApiClient();
            var updated = await api.RefreshAsync(record, runId, _accounts.Token(record.Binding.AccountId), _cancel.Token);
            _runs.Update(updated); Reload(updated.Id);
        })));
        recovery.Controls.Add(GitHubUi.Button("已核查没有运行", () =>
        {
            try
            {
                var record = Selected();
                if (record.RunId.HasValue || !record.Pending) throw new InvalidOperationException("该任务已有运行或已结束，请刷新状态。");
                if (MessageBox.Show(this, "请确认已经在 GitHub 检查工作流记录，且本次请求没有创建运行。\n确认后会允许再次发布；此操作不会取消远端运行。", "解除待确认状态", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                _runs.Update(record with { State = "acknowledged", Conclusion = "用户已核查没有创建运行。" }); Reload(record.Id);
            }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        recovery.Controls.Add(GitHubUi.Button("已核查运行已结束", () =>
        {
            try
            {
                var record = Selected();
                if (!record.RunId.HasValue || !record.Pending) throw new InvalidOperationException("此操作仅用于已有运行 ID 且尚未结束的本地记录。");
                if (MessageBox.Show(this, "请优先刷新状态。仅当原运行已无法查询时，人工确认 GitHub 及服务器上的任务确已结束，再解除阻塞。\n此操作不会停止远端任务，也不会将发布结果标记为成功。确认已核查？", "核查运行结束", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                _runs.Update(record with { State = "acknowledged", Conclusion = "用户已核查远端任务结束；发布结果以远端记录为准。" }); Reload(record.Id);
            }
            catch (Exception ex) { GitHubUi.Error(this, ex); }
        }));
        GitHubUi.Row(_table, "", recovery);
        GitHubUi.Row(_table, "提示", new Label { AutoSize = true, Text = "运行每 15 秒查询一次；关闭窗口不会取消 GitHub 任务。结果待确认时请先核查，不会自动重发。" });
        Controls.Add(_table);
        _history.SelectedIndexChanged += (_, _) => ShowStatus();
        Reload();
        _timer.Tick += async (_, _) =>
        {
            if (!_busy && _history.SelectedItem is GitHubRunRecord { Pending: true, RunId: not null }) await ExecuteAsync(RefreshAsync, false);
        };
        Shown += (_, _) => _timer.Start();
        FormClosing += (_, e) => { if (_busy) { _closeRequested = true; _cancel.Cancel(); e.Cancel = true; } };
        FormClosed += (_, _) => { _timer.Dispose(); _cancel.Dispose(); };
    }
    private GitHubRunRecord Selected() => _history.SelectedItem as GitHubRunRecord ?? throw new InvalidOperationException("请先选择一条任务记录。");
    private void Reload(string? id = null)
    {
        id ??= (_history.SelectedItem as GitHubRunRecord)?.Id;
        _history.Items.Clear();
        var all = _runs.History(_allServices ? null : _serviceId, _binding).ToArray();
        _history.Items.AddRange(all);
        if (all.Length > 0) _history.SelectedItem = all.FirstOrDefault(r => r.Id == id) ?? all[0];
        ShowStatus();
    }
    private void ShowStatus()
    {
        if (_history.SelectedItem is not GitHubRunRecord record) { _status.Text = "尚未触发 GitHub 发布。"; return; }
        _status.Text = $"服务：{record.ServiceName}\r\n{record.Binding.Repository} · {record.Binding.Branch}\r\n{record.Binding.Workflow} · {record.Binding.ProjectPath}\r\n状态：{record.State}    结果：{record.Conclusion}\r\n运行 ID：{record.RunId?.ToString() ?? "待核查"}\r\n实际提交：{record.HeadSha}\r\n请求时间：{record.SentAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
    }
    private async Task DispatchAsync()
    {
        if (_allServices) throw new InvalidOperationException("请在主界面选择具体服务后发布。");
        _binding.Validate();
        if (_localBusy()) throw new InvalidOperationException("该服务仍有本地/SFTP 任务，请等待任务结束。");
        var token = _accounts.Token(_binding.AccountId);
        if (MessageBox.Show(this, $"将触发 GitHub Actions 发布：\n仓库：{_binding.Repository}\n分支：{_binding.Branch}\n工作流：{_binding.Workflow}\n项目：{_binding.ProjectPath}\n\n工作流可能会更新服务器。确定发布？", "确认 GitHub 发布", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        using var api = new GitHubApiClient();
        _status.Text = "正在检查固定分支、工作流和项目路径…";
        await api.ValidateAsync(_binding, token, _cancel.Token);
        _cancel.Token.ThrowIfCancellationRequested();
        if (_localBusy()) throw new InvalidOperationException("该服务仍有本地/SFTP 任务，请等待任务结束。");
        var record = _runs.Begin(_serviceId, _serviceName, _binding);
        _status.Text = "正在提交发布请求…";
        var result = await api.DispatchAsync(record, token, _runs, _cancel.Token);
        Reload(result.Id);
    }
    private async Task RefreshAsync()
    {
        var record = Selected();
        if (!record.RunId.HasValue) throw new InvalidOperationException("运行 ID 未确认，请打开 GitHub 核查后关联运行。");
        using var api = new GitHubApiClient();
        var result = await api.RefreshAsync(record, record.RunId.Value, _accounts.Token(record.Binding.AccountId), _cancel.Token);
        _runs.Update(result); Reload(result.Id);
        _timer.Start();
    }
    private async Task ExecuteAsync(Func<Task> action, bool showDialog = true)
    {
        if (_busy) return;
        _busy = true; _table.Enabled = false; UseWaitCursor = true;
        try { await action(); }
        catch (Exception ex)
        {
            if (showDialog) GitHubUi.Error(this, ex);
            else { _timer.Stop(); _status.AppendText("\r\n自动查询已暂停，请检查授权或网络后手动刷新。"); }
        }
        finally { _busy = false; _table.Enabled = true; UseWaitCursor = false; if (_closeRequested) Close(); }
    }
}
