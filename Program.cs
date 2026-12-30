using System.Windows;
using System.IO;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DeskRecall.Tests")]
namespace DesktopLayoutAssistant;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, "Local\\DesktopLayoutAssistant", out var first);
        if (!first)
        {
            MessageBox.Show("桌面布局助手正在运行，请从系统托盘打开或退出旧版。", "DeskRecall");
            return;
        }
        try
        {
            var app = new Application();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopLayoutAssistant");
            app.Run(new MainWindow(new LayoutStore(folder), new IconLayoutService(), DisplayProfile.Current));
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "DeskRecall 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { instance.ReleaseMutex(); }
    }
}
