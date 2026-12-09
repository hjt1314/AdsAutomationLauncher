using AdsAutomationLauncher.Models;
using AdsAutomationLauncher.Services;

namespace AdsAutomationLauncher;

/// <summary>仅修改复制服务的名称及本地、远程目录，保存前不改变原配置。</summary>
public class ServiceCopyForm : Form
{
    private readonly ServiceConfig _source;
    private readonly TextBox _nameBox = new();
    private readonly TextBox _localBox = new();
    private readonly TextBox _remoteBox = new();
    public ServiceConfig? Result { get; private set; }

    public ServiceCopyForm(ServiceConfig source)
    {
        _source = source;
        var remote = source.Publish;
        Text = "复制服务";
        Font = new Font("Microsoft YaHei UI", 9F);
        ClientSize = new Size(720, 270);
        MinimumSize = new Size(640, 310);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12), AutoScroll = true };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _nameBox.Text = source.Name + " - 副本";
        _localBox.Text = remote.BuildBeforePublish ? source.LocalSourceDir : remote.LocalDirectory;
        _remoteBox.Text = remote.RemoteDirectory;
        AddRow(table, "服务名称", _nameBox);

        var localRow = new TableLayoutPanel { ColumnCount = 2, Margin = Padding.Empty };
        localRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        localRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        _localBox.Dock = DockStyle.Fill;
        var browse = new Button { Text = "浏览…", Dock = DockStyle.Fill };
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            {
                Description = remote.BuildBeforePublish ? "选择源码目录" : "选择待发布文件目录",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(_localBox.Text) ? _localBox.Text : ""
            };
            if (picker.ShowDialog(this) == DialogResult.OK) _localBox.Text = picker.SelectedPath;
        };
        localRow.Controls.Add(_localBox, 0, 0);
        localRow.Controls.Add(browse, 1, 0);
        AddRow(table, remote.BuildBeforePublish ? "本地源码目录" : "本地发布文件目录", localRow);
        AddRow(table, "服务器发布目录", _remoteBox);
        var hint = new Label
        {
            Text = $"复制自：{source.Name}；服务器：{remote.Host}\n其他发布设置继承原服务，进程名称跟随新服务名称。保存仅新增配置，不执行发布。",
            Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0)
        };
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.Controls.Add(hint, 0, table.RowCount++);
        table.SetColumnSpan(hint, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Width = 96 };
        var save = new Button { Text = "保存副本", Width = 96 };
        save.Click += (_, _) => TrySave();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        Controls.Add(table);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;
    }

    private static void AddRow(TableLayoutPanel table, string label, Control input)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0, 4, 0, 4);
        table.Controls.Add(input, 1, row);
    }

    internal static ServiceConfig CreateCopy(ServiceConfig source, string name, string localDirectory, string remoteDirectory)
    {
        name = name.Trim();
        localDirectory = localDirectory.Trim();
        remoteDirectory = remoteDirectory.Trim();
        if (name.Length == 0) throw new InvalidOperationException("请填写服务名称。");
        if (source.Publish.Kind == PublishKind.DotNet && !RemotePublishManager.IsValidProcessName(name))
            throw new InvalidOperationException(RemotePublishManager.ProcessNameError);
        if (!Path.IsPathFullyQualified(localDirectory) || !Directory.Exists(localDirectory))
            throw new InvalidOperationException("请选择存在的本地完整目录。");
        if (!System.Text.RegularExpressions.Regex.IsMatch(remoteDirectory, @"^[A-Za-z]:[\\/]") ||
            remoteDirectory.Contains('"') || remoteDirectory.Any(c => c < 32))
            throw new InvalidOperationException("请填写服务器上的完整 Windows 目录，例如 D:\\Services\\NewService。");
        var target = Path.GetFullPath(remoteDirectory);
        if (target.TrimEnd('\\', '/') == Path.GetPathRoot(target)!.TrimEnd('\\', '/'))
            throw new InvalidOperationException("服务器发布目录不能是磁盘根目录。");

        var publish = source.Publish.Copy();
        publish.RemoteDirectory = target;
        if (!publish.BuildBeforePublish) publish.LocalDirectory = Path.GetFullPath(localDirectory);
        publish.ProcessName = "";
        publish.InitialProcessId = 0;
        publish.InitialProcessCreatedUtc = "";
        publish.InitialExecutablePath = "";
        return new ServiceConfig
        {
            Id = Guid.NewGuid().ToString("N"), Name = name,
            WorkingDirectory = source.WorkingDirectory, Command = source.Command,
            LocalSourceDir = publish.BuildBeforePublish ? Path.GetFullPath(localDirectory) : source.LocalSourceDir,
            ProjectPath = source.ProjectPath, SkipDefaultConfigs = source.SkipDefaultConfigs,
            UpdateSkipPatterns = source.UpdateSkipPatterns.ToList(), Publish = publish,
            GitHub = source.GitHub?.Copy() ?? new()
        };
    }

    private void TrySave()
    {
        try
        {
            Result = CreateCopy(_source, _nameBox.Text, _localBox.Text, _remoteBox.Text);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "无法复制服务", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
