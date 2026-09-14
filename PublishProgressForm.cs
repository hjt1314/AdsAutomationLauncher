using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AdsAutomationLauncher;

/// <summary>发布任务的独立进度窗口；运行中关闭仅收起，任务生命周期由主窗体管理。</summary>
internal sealed class PublishProgressForm : Form
{
    private readonly string _serviceName;
    private readonly string _operation;
    private readonly string _targetDescription;
    private readonly Label _status;
    private readonly Label _elapsed;
    private readonly Label _hint;
    private readonly RichTextBox _logBox;
    private readonly CheckBox _followLatest;
    private readonly Button _close;
    private readonly Button _cancelQueued;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly StringBuilder _pendingLog = new();
    private bool _updatingLog;

    public bool IsFinished { get; private set; }

    [System.ComponentModel.DefaultValue(true)]
    public bool AutoCloseOnSuccess { get; set; } = true;

    /// <summary>请求取消尚未开始的任务；执行与取消的互斥由主窗体决定。</summary>
    public event EventHandler? CancelQueuedRequested;

    public PublishProgressForm(string serviceName, string operation, string targetDescription)
    {
        _serviceName = serviceName;
        _operation = operation;
        _targetDescription = targetDescription.ReplaceLineEndings(Environment.NewLine);
        Text = $"{operation} · {serviceName}";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(900, 570);
        MinimumSize = new Size(800, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(245, 247, 250);
        ShowInTaskbar = true;
        Padding = new Padding(18);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = BackColor,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 97));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106));
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        heading.Controls.Add(new Label
        {
            Text = serviceName, Dock = DockStyle.Fill, AutoEllipsis = true,
            Font = new Font(Font.FontFamily, 13F, FontStyle.Bold), ForeColor = Color.FromArgb(31, 41, 55),
            TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
        }, 0, 0);
        var copyTarget = CreateButton("复制目标");
        copyTarget.Click += (_, _) => CopyText(_targetDescription);
        heading.Controls.Add(copyTarget, 1, 0);
        var target = new TextBox
        {
            Text = _targetDescription, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
            BackColor = BackColor, ForeColor = Color.FromArgb(85, 98, 116), Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, WordWrap = true, Margin = new Padding(0, 7, 0, 3),
        };
        heading.Controls.Add(target, 0, 1);
        heading.SetColumnSpan(target, 2);
        layout.Controls.Add(heading, 0, 0);

        var statusPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = Color.White,
            Padding = new Padding(12, 7, 12, 7), Margin = new Padding(0, 2, 0, 4),
        };
        statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
        statusPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        statusPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        _status = new Label
        {
            Text = $"准备{operation}", Dock = DockStyle.Fill, AutoEllipsis = true,
            Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(37, 99, 235), Margin = Padding.Empty,
        };
        _elapsed = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopRight, ForeColor = Color.DimGray, Margin = Padding.Empty };
        _hint = new Label
        {
            Text = "可返回主列表继续操作；完成后自动关闭，失败时保留日志。", Dock = DockStyle.Fill,
            AutoEllipsis = true, ForeColor = Color.FromArgb(107, 114, 128), Margin = Padding.Empty,
        };
        statusPanel.Controls.Add(_status, 0, 0);
        statusPanel.Controls.Add(_elapsed, 1, 0);
        statusPanel.Controls.Add(_hint, 0, 1);
        statusPanel.SetColumnSpan(_hint, 2);
        layout.Controls.Add(statusPanel, 0, 1);

        var logHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
        logHeader.Controls.Add(new Label
        {
            Text = "执行日志", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(55, 65, 81), Margin = Padding.Empty,
        }, 0, 0);
        _followLatest = new CheckBox { Text = "跟随最新", Checked = true, AutoSize = true, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        logHeader.Controls.Add(_followLatest, 1, 0);
        layout.Controls.Add(logHeader, 0, 2);
        _logBox = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, DetectUrls = false,
            BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White,
            ForeColor = Color.FromArgb(31, 41, 55), Font = new Font("Consolas", 9.5F),
            HideSelection = false, ScrollBars = RichTextBoxScrollBars.Both, Margin = Padding.Empty,
        };
        _logBox.VScroll += (_, _) => { if (!_updatingLog) _followLatest.Checked = false; };
        _followLatest.CheckedChanged += (_, _) =>
        {
            if (!_followLatest.Checked) return;
            _updatingLog = true;
            try { _logBox.Select(_logBox.TextLength, 0); _logBox.ScrollToCaret(); }
            finally { _updatingLog = false; }
        };
        layout.Controls.Add(_logBox, 0, 3);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty,
        };
        _close = CreateButton("后台运行");
        _close.Width = 118;
        _close.BackColor = Color.FromArgb(37, 99, 235);
        _close.ForeColor = Color.White;
        _close.FlatAppearance.BorderSize = 0;
        _close.Click += (_, _) => Close();
        var copyLog = CreateButton("复制日志");
        copyLog.Click += (_, _) => { FlushLog(); CopyText(_logBox.Text); };
        _cancelQueued = CreateButton("取消排队");
        _cancelQueued.Visible = false;
        _cancelQueued.Enabled = false;
        _cancelQueued.Click += (_, _) => CancelQueuedRequested?.Invoke(this, EventArgs.Empty);
        actions.Controls.Add(_close);
        actions.Controls.Add(copyLog);
        actions.Controls.Add(_cancelQueued);
        layout.Controls.Add(actions, 0, 4);
        Controls.Add(layout);

        _timer = new System.Windows.Forms.Timer { Interval = 100 };
        _timer.Tick += (_, _) => { FlushLog(); UpdateElapsed(); };
        _timer.Start();
        UpdateElapsed();
    }

    private static Button CreateButton(string text) => new()
    {
        Text = text, Width = 100, Height = 33, FlatStyle = FlatStyle.Flat,
        BackColor = Color.White, ForeColor = Color.FromArgb(55, 65, 81),
        Margin = new Padding(8, 0, 0, 0), Cursor = Cursors.Hand,
    };

    /// <summary>在 UI 线程追加日志；合并密集回调，查看历史时保留选区和滚动位置。</summary>
    public void AppendLog(string message)
    {
        if (IsDisposed || Disposing) return;
        _pendingLog.AppendLine(message);
        if (IsFinished) FlushLog();
    }

    /// <summary>在 UI 线程更新当前阶段，不改变任务状态。</summary>
    public void SetStatus(string status)
    {
        if (!IsDisposed && !Disposing && !IsFinished) _status.Text = status;
    }

    /// <summary>在 UI 线程显示或隐藏取消排队入口；已经执行的任务不提供取消操作。</summary>
    public void SetQueued(bool queued)
    {
        if (IsDisposed || Disposing || IsFinished) return;
        _cancelQueued.Visible = queued;
        _cancelQueued.Enabled = queued;
        _hint.Text = queued ? "任务已加入队列；开始执行前可取消排队。" : "可返回主列表继续操作；完成后自动关闭，失败时保留日志。";
        if (queued) SetStatus("等待执行");
    }

    /// <summary>在 UI 线程结束展示；默认仅确定成功且无警告时关闭，其余结果保留并恢复可见。</summary>
    public void Complete(bool success, bool pending, string message, bool hasWarning = false)
    {
        if (IsDisposed || Disposing || IsFinished) return;
        IsFinished = true;
        _watch.Stop();
        _timer.Stop();
        _cancelQueued.Visible = false;
        _cancelQueued.Enabled = false;
        FlushLog();
        UpdateElapsed();
        _close.Text = "关闭";
        _status.Text = pending ? "结果待确认" : success ? hasWarning ? "执行成功，需检查提醒" : $"{_operation}完成" : $"{_operation}未完成";
        _status.ForeColor = pending || hasWarning ? Color.FromArgb(161, 98, 7) : success ? Color.FromArgb(21, 128, 61) : Color.FromArgb(185, 28, 28);
        _hint.Text = string.IsNullOrWhiteSpace(message) ? "请查看下方执行日志。" : message;
        Text = $"{_status.Text} · {_serviceName}";
        if (success && !pending && !hasWarning && AutoCloseOnSuccess)
        {
            Close();
            return;
        }
        if (!string.IsNullOrWhiteSpace(message)) AppendLog(message);
        if (Owner?.WindowState == FormWindowState.Minimized) Owner.WindowState = FormWindowState.Normal;
        if (!Visible)
        {
            if (Owner != null) Show(Owner);
            else Show();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    /// <summary>首次显示或重新展开进度；不会启动或重启业务任务。</summary>
    public void ShowProgress(IWin32Window owner)
    {
        if (IsDisposed || Disposing) return;
        if (!Visible) Show(owner);
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 保留窗口句柄供在途任务的 UI 回调和首次服务器指纹确认使用。
        if (!IsFinished)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer?.Dispose();
        base.Dispose(disposing);
    }

    private void UpdateElapsed()
    {
        var elapsed = _watch.Elapsed;
        _elapsed.Text = $"耗时 {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private void FlushLog()
    {
        if (_pendingLog.Length == 0 || _logBox.IsDisposed) return;
        var text = _pendingLog.ToString();
        _pendingLog.Clear();
        var start = _logBox.SelectionStart;
        var length = _logBox.SelectionLength;
        var position = new NativePoint();
        if (!_followLatest.Checked && _logBox.IsHandleCreated) SendMessage(_logBox.Handle, 0x04DD, IntPtr.Zero, ref position);
        _updatingLog = true;
        try
        {
            _logBox.AppendText(text);
            if (_followLatest.Checked)
            {
                _logBox.Select(_logBox.TextLength, 0);
                _logBox.ScrollToCaret();
            }
            else
            {
                _logBox.Select(start, length);
                if (_logBox.IsHandleCreated) SendMessage(_logBox.Handle, 0x04DE, IntPtr.Zero, ref position);
            }
        }
        finally { _updatingLog = false; }
    }

    private void CopyText(string text)
    {
        try
        {
            if (string.IsNullOrEmpty(text)) return;
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "复制失败：" + ex.Message, "复制", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, ref NativePoint position);
}
