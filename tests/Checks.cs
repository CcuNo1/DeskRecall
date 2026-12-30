using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopLayoutAssistant;

internal sealed class MemoryDesktop : IDesktop
{
    public List<DesktopIcon> Items = Enumerable.Range(0, 23)
        .Select(i => new DesktopIcon($"Demo {i}", 0, i < 18 ? 60 + 132 * (i / 9) : 2420, 55 + 144 * (i % 9))).ToList();
    public List<DesktopIcon> ReadItems() => [.. Items];
    public RestoreResult Restore(List<DesktopIcon> saved)
    {
        Items = [.. saved];
        return new(saved.Count, 0);
    }
    public void Arrange() => throw new InvalidOperationException();
}

internal static class Checks
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--display"))
        {
            var actual = DisplayProfile.Current();
            Console.WriteLine($"{actual.Mode} {actual.Width}x{actual.Height} {actual.Ratio} {actual.Primary.Dpi} dpi");
            Check(actual.Width > 0 && actual.Height > 0, "Windows display detection");
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopLayoutAssistant");
            Console.WriteLine("Legacy layouts readable: " + new LayoutStore(folder).Legacy(actual).Count());
        }
        var app = new Application();
        var folderName = Directory.CreateTempSubdirectory("DeskRecallTest").FullName;
        try
        {
            var store = new LayoutStore(folderName);
            var desktop = new MemoryDesktop();
            var external = new DisplayProfile("外接显示器", [new("demo", 0, 0, 2560, 1440, true, 144)], "one");
            var profile = external;
            var window = new MainWindow(store, desktop, () => profile, false);
            Check(window.Slots.Items.Count == 3 && !window.RestoreButton.IsEnabled, "three empty slots");
            Click(window.SaveButton);
            Check(window.Map.Children.Count == 23 && window.RestoreButton.IsEnabled, "save and preview");
            if (args.Contains("--render"))
            {
                window.Width = 1440;
                window.Height = 964;
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1440, 964));
                root.Arrange(new Rect(0, 0, 1440, 964));
                root.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1440, 964, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory("artifacts");
                using var file = File.Create("artifacts/WPF.png");
                encoder.Save(file);
            }
            desktop.Items[0] = desktop.Items[0] with { X = 320 };
            Click(window.RestoreButton);
            Check(desktop.Items[0].X == 60 && window.UndoButton.IsEnabled, "restore and capture undo");
            Click(window.UndoButton);
            Check(desktop.Items[0].X == 320, "undo");
            window.Slots.SelectedIndex = 1;
            Check(!window.RestoreButton.IsEnabled, "slot selection");
            window.Slots.SelectedIndex = 0;
            profile = external with { Mode = "双屏复制", Targets = "two" };
            Check(window.RefreshDisplay() && !window.RestoreButton.IsEnabled, "clone isolation");
            profile = new("笔记本", [new("internal", 0, 0, 2560, 1600, true, 144)], "internal");
            Check(window.RefreshDisplay() && profile.Ratio == "16:10", "laptop ratio");
            profile = external with { Screens = [external.Primary with { Dpi = 96 }] };
            Check(window.RefreshDisplay() && !window.RestoreButton.IsEnabled, "DPI isolation");
            profile = new("双屏扩展", [new("left", -1920, 0, 1920, 1080, false, 96), external.Primary], "both");
            Check(window.RefreshDisplay() && profile.Width == 4480 && !window.UndoButton.IsEnabled, "extended desktop");
            profile = external;
            Check(window.RefreshDisplay() && window.RestoreButton.IsEnabled && desktop.Items[0].X == 320, "no automatic movement");
            for (int i = 0; i < 11; i++) Click(window.RestoreButton);
            var reloaded = new LayoutStore(folderName).Get(profile.Key);
            Check(reloaded.Slots[0].Items?.Count == 23 && reloaded.History.Count == 10, "persistence and history cap");
            window.Close();
        }
        finally { Directory.Delete(folderName, true); }
    }
}
