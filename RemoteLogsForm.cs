using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>查看单个服务各启动批次的输出；关闭窗口只断开日志读取，不操作服务器进程。</summary>
public sealed class RemoteLogsForm : Form
{
    private readonly RemoteRuntimeLogReader _reader;
    private readonly RemotePublishSettings _settings;
    private readonly ComboBox _batches = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _output = LogBox();
    private readonly TextBox _error = LogBox();
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _batchInfo = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _pause = new() { Text = "暂停刷新", AutoSize = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private bool _busy, _closed, _paused, _updatingList;
    private DateTime _nextListRefresh = DateTime.MinValue;

    public RemoteLogsForm(string serviceName, RemotePublishSettings settings)
    {
        _settings = settings.Copy();
        _reader = new RemoteRuntimeLogReader(_settings);
        Text = "运行日志 · " + serviceName;
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(1040, 640);
        MinimumSize = new Size(760, 460);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 6 };
        foreach (var height in new[] { 48F, 36F, 30F, 38F }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.Controls.Add(new Label {
            Dock = DockStyle.Fill,
            Text = "选择启动批次，查看该进程的控制台输出。每 2 秒刷新；暂停后可选择并复制文字。\n仅新版远程发布后启动的进程会保存日志；旧进程未保存的输出无法补读。"
        }, 0, 0);
        var selection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selection.Controls.Add(new Label { Text = "启动批次", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        selection.Controls.Add(_batches, 1, 0);
        layout.Controls.Add(selection, 0, 1);
        layout.Controls.Add(_batchInfo, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var refresh = new Button { Text = "刷新批次", AutoSize = true };
        refresh.Click += async (_, _) => await RefreshAsync(true);
        _pause.Click += async (_, _) => {
            _paused = !_paused;
            _pause.Text = _paused ? "继续刷新" : "暂停刷新";
            if (_paused) _status.Text = "已暂停刷新，可选择并复制日志。";
            else await RefreshAsync();
        };
        var copy = new Button { Text = "复制当前页", AutoSize = true };
        copy.Click += (_, _) => {
            var box = _tabs.SelectedIndex == 1 ? _error : _output;
            var text = box.SelectionLength > 0 ? box.SelectedText : box.Text;
            if (text.Length == 0) { _status.Text = "当前没有可复制的输出。"; return; }
            try { Clipboard.SetText(text); _status.Text = "已复制" + (box.SelectionLength > 0 ? "选中文字。" : "当前页日志。"); }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        };
        var copyPath = new Button { Text = "复制服务器路径", AutoSize = true };
        copyPath.Click += (_, _) => {
            var path = _batches.SelectedItem is RemoteLogBatch batch ? Path.Combine(_reader.WindowsRoot, batch.Id) : _reader.WindowsRoot;
            try { Clipboard.SetText(path); _status.Text = "已复制服务器日志目录，可通过 SFTP 查看完整文件。"; }
            catch (Exception ex) { _status.Text = "复制失败：" + ex.Message; }
        };
        var close = new Button { Text = "关闭", AutoSize = true };
        close.Click += (_, _) => Close();
        actions.Controls.AddRange(new Control[] { refresh, _pause, copy, copyPath, close });
        layout.Controls.Add(actions, 0, 3);
        var stdout = new TabPage("标准输出（含程序日志）"); stdout.Controls.Add(_output);
        var stderr = new TabPage("错误输出"); stderr.Controls.Add(_error); _error.ForeColor = Color.DarkRed;
        _tabs.TabPages.AddRange(new[] { stdout, stderr });
        layout.Controls.Add(_tabs, 0, 4);
        layout.Controls.Add(_status, 0, 5);
        Controls.Add(layout);
        CancelButton = close;
        _batches.SelectedIndexChanged += async (_, _) => {
            if (_updatingList) return;
            _output.Clear(); _error.Clear(); UpdateBatchInfo();
            await RefreshAsync();
        };
        _timer.Tick += async (_, _) => { if (!_paused) await RefreshAsync(); };
        Shown += async (_, _) => { _timer.Start(); await RefreshAsync(true); };
        FormClosed += (_, _) => {
            _closed = true; _timer.Stop(); _timer.Dispose();
            // 正在读取时由该读取的 finally 释放，避免并发 Dispose 与 SFTP 操作冲突。
            if (!_busy) _reader.Dispose();
        };
    }

    private static TextBox LogBox() => new() {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 10F), BackColor = SystemColors.Window
    };

    private void UpdateBatchInfo()
    {
        if (_batches.SelectedItem is not RemoteLogBatch batch) { _batchInfo.Text = "尚无启动日志记录。"; return; }
        _batchInfo.Text = !string.IsNullOrEmpty(batch.LaunchError) ? "本次启动失败：" + batch.LaunchError :
            $"所选记录 PID {batch.ProcessId} · 进程当前是否存活请看主列表；异常也可能出现在“标准输出”中。";
    }

    private async Task RefreshAsync(bool reloadList = false)
    {
        if (_busy || _closed) return;
        _busy = true;
        var pausedAtStart = _paused;
        try
        {
            if (reloadList || DateTime.UtcNow >= _nextListRefresh)
            {
                _status.Text = "正在读取启动批次…";
                var batches = await Task.Run(_reader.ListBatches);
                if (_closed) return;
                var selected = (_batches.SelectedItem as RemoteLogBatch)?.Id;
                var before = selected;
                _updatingList = true;
                try
                {
                    _batches.Items.Clear();
                    _batches.Items.AddRange(batches.Cast<object>().ToArray());
                    var chosen = batches.FirstOrDefault(b => b.Id == selected) ??
                        batches.FirstOrDefault(b => b.ProcessId == _settings.InitialProcessId && b.CreatedUtc == _settings.InitialProcessCreatedUtc) ?? batches.FirstOrDefault();
                    _batches.SelectedItem = chosen;
                    if (before != chosen?.Id) { _output.Clear(); _error.Clear(); }
                }
                finally { _updatingList = false; }
                UpdateBatchInfo();
                _nextListRefresh = DateTime.UtcNow.AddSeconds(10);
            }
            if (_batches.SelectedItem is not RemoteLogBatch batch)
            {
                _status.Text = "尚无日志。用新版远程发布并启动后会开始记录；已有日志时请核对服务 DLL 和 SFTP 父目录映射。";
                return;
            }
            var snapshot = await Task.Run(() => _reader.Read(batch.Id, batch.CodePage));
            if (_closed || (!pausedAtStart && _paused) || (_batches.SelectedItem as RemoteLogBatch)?.Id != batch.Id) return;
            SetLog(_output, snapshot.Output.Text); SetLog(_error, snapshot.Error.Text);
            _status.ForeColor = SystemColors.ControlText;
            _status.Text = (_paused ? "已暂停 · " : "更新于 " + DateTime.Now.ToString("HH:mm:ss") + " · ") +
                $"输出 {snapshot.Output.FileBytes:N0} 字节 / 错误 {snapshot.Error.FileBytes:N0} 字节 · {snapshot.Output.EncodingName}/{snapshot.Error.EncodingName}" +
                (snapshot.Output.Truncated || snapshot.Error.Truncated ? " · 仅显示每个文件最后 256 KB，完整日志保留在服务器。" : " · 尚无内容表示该标准流还没有输出。");
        }
        catch (Exception ex)
        {
            _reader.Dispose();
            if (!_closed) { _status.ForeColor = Color.DarkRed; _status.Text = "读取失败，显示内容为上次结果：" + ex.Message; }
        }
        finally { _busy = false; if (_closed) _reader.Dispose(); }
    }

    private static void SetLog(TextBox box, string text)
    {
        if (box.Text == text) return;
        box.Text = text;
        box.SelectionStart = box.TextLength;
        box.ScrollToCaret();
    }
}
