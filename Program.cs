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
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeskRecall.Show", out var created);
        if (!first)
        {
            if (!created) wake.Set();
            else MessageBox.Show("请先右键系统托盘里的桌面布局助手，退出旧版。", "DeskRecall");
            return;
        }
        try
        {
            var app = new Application();
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopLayoutAssistant");
            var window = new MainWindow(new LayoutStore(folder), new IconLayoutService(), DisplayProfile.Current);
            var listener = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) =>
                app.Dispatcher.BeginInvoke(window.ShowWindow), null, Timeout.Infinite, false);
            try { app.Run(window); }
            finally { listener.Unregister(null); }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "DeskRecall 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { instance.ReleaseMutex(); }
    }
}
