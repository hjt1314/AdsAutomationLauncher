using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>预览并归档历史发布；用户确认具体批次后才发送移动请求，运行日志不在此范围内。</summary>
internal sealed class PublishCleanupForm : Form
{
    private sealed record ServiceChoice(string Label, RemotePublishSettings Settings)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox _services = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Button _scan = new() { Text = "扫描历史", AutoSize = true };
    private readonly Button _selectAll = new() { Text = "选择可归档项", AutoSize = true };
    private readonly Button _clear = new() { Text = "清空选择", AutoSize = true };
    private readonly Button _archive = new() { Text = "归档选中", AutoSize = true, Enabled = false };
    private readonly Button _close = new() { Text = "关闭", AutoSize = true };
    private readonly Label _summary = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox _target = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly TextBox _results = new() { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, BackgroundColor = SystemColors.Window
    };
    private bool _busy;
    private string _archiveRoot = "";

    internal PublishCleanupForm(IEnumerable<ServiceConfig> services)
    {
        Text = "历史发布清理 · 可恢复归档";
        Font = new Font("Microsoft YaHei UI", 9F);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1100, 650);
        MinimumSize = new Size(860, 570);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        var serviceRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        serviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
        serviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        serviceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        serviceRow.Controls.Add(new Label { Text = "服务", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        serviceRow.Controls.Add(_services, 1, 0);
        serviceRow.Controls.Add(_scan, 2, 0);
        layout.Controls.Add(serviceRow, 0, 0);
        layout.Controls.Add(_target, 0, 1);
        layout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "仅将超过 72 小时的成功批次移入同目录下 history-archive；同盘归档不释放磁盘空间。\n保留最近两次成功发布、失败或待确认批次、活动任务及 SQL 依赖；运行日志不参与清理。大小“—”表示保护项未统计。"
        }, 0, 2);
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "selected", HeaderText = "选择", FillWeight = 6, MinimumWidth = 45 });
        AddColumn("batch", "发布批次", 23, 175);
        AddColumn("updated", "最后状态时间（本地）", 18, 148);
        AddColumn("state", "状态", 10, 70);
        AddColumn("size", "大小", 9, 75);
        AddColumn("reason", "处理说明", 34, 245);
        layout.Controls.Add(_grid, 0, 3);
        layout.Controls.Add(_summary, 0, 4);
        layout.Controls.Add(_results, 0, 5);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        actions.Controls.AddRange([_selectAll, _clear, _archive, _close]);
        layout.Controls.Add(actions, 0, 6);
        Controls.Add(layout);

        foreach (var service in services.Where(service => !string.IsNullOrWhiteSpace(service.Publish?.Host)))
            _services.Items.Add(new ServiceChoice($"{service.Publish.Host}:{service.Publish.Port} / {service.Name}", service.Publish.Copy()));
        _services.SelectedIndexChanged += (_, _) => ResetPreview();
        if (_services.Items.Count > 0) _services.SelectedIndex = 0;
        else ResetPreview();
        _scan.Click += async (_, _) => await ScanAsync();
        _archive.Click += async (_, _) => await ArchiveAsync();
        _selectAll.Click += (_, _) =>
        {
            var count = 0;
            foreach (DataGridViewRow row in _grid.Rows)
                row.Cells[0].Value = row.Tag is PublishCleanupBatch { Eligible: true } && count++ < 100;
            UpdateSelection();
        };
        _clear.Click += (_, _) =>
        {
            foreach (DataGridViewRow row in _grid.Rows) row.Cells[0].Value = false;
            UpdateSelection();
        };
        _close.Click += (_, _) => Close();
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellBeginEdit += (_, e) =>
        {
            if (_busy || e.ColumnIndex != 0 || _grid.Rows[e.RowIndex].Tag is not PublishCleanupBatch { Eligible: true }) e.Cancel = true;
        };
        _grid.CellValueChanged += (_, _) => UpdateSelection();
        FormClosing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true;
            _summary.Text = "正在等待服务器结果，请暂勿关闭窗口。";
        };
        SetBusy(false);
    }

    private void AddColumn(string name, string title, float weight, int minimum)
        => _grid.Columns.Add(new DataGridViewTextBoxColumn
        { Name = name, HeaderText = title, FillWeight = weight, MinimumWidth = minimum, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });

    private void ResetPreview()
    {
        _grid.Rows.Clear();
        _archiveRoot = "";
        _target.Text = (_services.SelectedItem as ServiceChoice)?.Settings.RemoteDirectory ?? "没有配置服务器的服务。";
        _results.Text = "选择服务后点击“扫描历史”。恢复时，将 history-archive 中对应批次移回原父目录，禁止覆盖同名目录。";
        UpdateSelection();
    }

    private List<PublishCleanupBatch> SelectedBatches() => _grid.Rows.Cast<DataGridViewRow>()
        .Where(row => row.Cells[0].Value is true && row.Tag is PublishCleanupBatch { Eligible: true })
        .Select(row => (PublishCleanupBatch)row.Tag!).ToList();

    private void UpdateSelection()
    {
        var selected = SelectedBatches();
        _summary.Text = $"已选 {selected.Count} 个 · {FormatBytes(selected.Sum(batch => batch.Bytes))} · 预计释放空间：0 B";
        _archive.Enabled = !_busy && selected.Count is > 0 and <= 100;
        _selectAll.Enabled = !_busy && _grid.Rows.Cast<DataGridViewRow>().Any(row => row.Tag is PublishCleanupBatch { Eligible: true });
        _clear.Enabled = !_busy && selected.Count > 0;
    }

    internal static string FormatBytes(long bytes) => bytes < 0 ? "—" :
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024d * 1024 * 1024):N2} GB" :
        bytes >= 1024L * 1024 ? $"{bytes / (1024d * 1024):N2} MB" :
        bytes >= 1024 ? $"{bytes / 1024d:N2} KB" : $"{bytes} B";

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _services.Enabled = !busy;
        _scan.Enabled = !busy && _services.SelectedItem != null;
        _close.Enabled = !busy;
        _grid.Enabled = !busy;
        UpdateSelection();
    }

    private void ShowPreview(PublishCleanupResult preview)
    {
        _archiveRoot = preview.ArchiveRoot;
        _grid.Rows.Clear();
        foreach (var batch in preview.Batches.OrderByDescending(batch => batch.UpdatedUtc, StringComparer.Ordinal))
        {
            var time = DateTimeOffset.TryParse(batch.UpdatedUtc, out var parsed) ? parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "—";
            var state = batch.State switch { "Succeeded" => "成功", "Failed" => "失败", "Running" => "进行中", _ => "待核查" };
            var index = _grid.Rows.Add(false, batch.Id, time, state, FormatBytes(batch.Bytes), batch.Reason);
            var row = _grid.Rows[index];
            row.Tag = batch;
            row.Cells[0].ReadOnly = !batch.Eligible;
            row.DefaultCellStyle.ForeColor = batch.Eligible ? SystemColors.ControlText : SystemColors.GrayText;
            row.Cells[1].ToolTipText = batch.Path;
        }
        _results.Text = $"归档目录：{_archiveRoot}\r\n扫描完成：{preview.Batches.Count} 个历史批次，其中 {preview.Batches.Count(batch => batch.Eligible)} 个可归档。\r\n恢复方式：确认无同名目录后，将归档批次移回原父目录。";
        UpdateSelection();
    }

    private async Task ScanAsync()
    {
        if (_busy || _services.SelectedItem is not ServiceChoice choice) return;
        ResetPreview();
        SetBusy(true);
        _summary.Text = "正在扫描服务器历史发布，请稍候…";
        try
        {
            var result = await Task.Run(() => RemotePublishCleanupManager.Scan(choice.Settings));
            ShowPreview(result);
        }
        catch (Exception ex) { _results.Text = "扫描失败：\r\n" + ex.Message; }
        finally { SetBusy(false); }
    }

    private async Task ArchiveAsync()
    {
        if (_busy || _services.SelectedItem is not ServiceChoice choice) return;
        var selected = SelectedBatches();
        if (selected.Count is 0 or > 100) return;
        var message = $"服务器 / 服务：{choice.Label}\n目标：{choice.Settings.RemoteDirectory}\n" +
            $"将 {selected.Count} 个批次（{FormatBytes(selected.Sum(batch => batch.Bytes))}）移至：\n{_archiveRoot}\n\n" +
            "同盘归档，不释放磁盘空间；文件保留，可移回恢复。\n归档前再次检查，变化或占用的批次会跳过。\n\n确认归档已勾选的批次？";
        if (MessageBox.Show(this, message, "确认历史发布归档", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SetBusy(true);
        _summary.Text = "正在归档，请等待服务器返回结果…";
        try
        {
            var result = await Task.Run(() => RemotePublishCleanupManager.Archive(choice.Settings, selected));
            _results.Text = "归档目录：" + _archiveRoot + "\r\n" + string.Join("\r\n", result.Results) + "\r\n请重新扫描查看剩余批次。";
        }
        catch (Exception ex) { _results.Text = "归档目录：" + _archiveRoot + "\r\n" + ex.Message; }
        finally
        {
            // 无论成功还是断线，旧预览均失效，用户必须重新扫描。
            _grid.Rows.Clear();
            SetBusy(false);
        }
    }
}
