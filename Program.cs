namespace AdsAutomationLauncher;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        try { Application.Run(new MainForm()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("无法读取或保存服务配置，已停止启动以保护现有数据。\n\n" + ex.Message,
                "配置读取失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
