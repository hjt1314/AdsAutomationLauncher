using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>沿用检测诊断入口，展示自动 SSH 自检与原本地进程诊断。</summary>
public sealed class SshSelfCheckForm : Form
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    public SshSelfCheckForm(RemoteSshSelfCheckManager manager, string localDiagnostics)
    {
        Text = "检测诊断 · SSH 自动自检";
        Font = new Font("Microsoft YaHei UI", 9F);
        Size = new Size(960, 650);
        MinimumSize = new Size(740, 460);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var sshPage = new TabPage("SSH 自动自检（57 / 77）");
        var localPage = new TabPage("本地进程诊断");
        TextBox MakeBox() => new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false };
        var sshText = MakeBox();
        var localText = MakeBox();
        localText.Text = localDiagnostics;
        sshPage.Controls.Add(sshText);
        localPage.Controls.Add(localText);
        tabs.TabPages.Add(sshPage);
        tabs.TabPages.Add(localPage);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(6), FlowDirection = FlowDirection.RightToLeft };
        var close = new Button { Text = "关闭窗口", AutoSize = true, Height = 30 };
        var pause = new Button { AutoSize = true, Height = 30 };
        var hint = new Label { Text = "关闭此窗口继续检查；退出启动器才停止。", AutoSize = true, Padding = new Padding(0, 8, 8, 0) };
        close.Click += (_, _) => Close();
        pause.Click += (_, _) => { manager.SetEnabled(!manager.Enabled); RefreshView(); };
        void RefreshView()
        {
            var text = manager.Describe();
            if (sshText.Text != text) sshText.Text = text;
            pause.Text = manager.Enabled ? "暂停自动自检" : "恢复自动自检";
            pause.Enabled = !manager.IsBusy;
        }
        actions.Controls.Add(close);
        actions.Controls.Add(pause);
        actions.Controls.Add(hint);
        Controls.Add(tabs);
        Controls.Add(actions);
        _timer.Tick += (_, _) => RefreshView();
        Shown += (_, _) => { RefreshView(); _timer.Start(); };
        FormClosed += (_, _) => { _timer.Stop(); _timer.Dispose(); };
        RefreshView();
    }
}
