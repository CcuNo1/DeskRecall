using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DesktopLayoutAssistant;

public partial class MainWindow : Window
{
    private readonly LayoutStore store;
    private readonly IDesktop desktop;
    private readonly Func<DisplayProfile> detect;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private DesktopTray? tray;
    private DisplayProfile profile;
    private LayoutGroup group;
    private bool refreshing;
    private Slot Current => group.Slots[group.Selected];

    internal MainWindow(LayoutStore store, IDesktop desktop, Func<DisplayProfile> detect, bool useTray = true)
    {
        this.store = store;
        this.desktop = desktop;
        this.detect = detect;
        profile = detect();
        group = store.Get(profile.Key);
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .95);
        if (useTray) SourceInitialized += (_, _) =>
        {
            tray = new DesktopTray((HwndSource)PresentationSource.FromVisual(this)!);
            tray.Open += ShowWindow;
            tray.Menu += TrayMenu;
            tray.DisplayChanged += () => { timer.Stop(); timer.Start(); };
        };
        Closed += (_, _) => { timer.Stop(); tray?.Dispose(); };
        timer.Tick += (_, _) => { timer.Stop(); Run(() => RefreshDisplay()); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && UndoButton.IsEnabled)
            {
                Undo(this, e);
                e.Handled = true;
            }
        };
        Refresh();
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "DeskRecall", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private bool Confirm(string question) => MessageBox.Show(this, question, "DeskRecall",
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleSize(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void ToggleSize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize(object sender, RoutedEventArgs e)
    {
        if (tray?.Available == true) Hide();
        else WindowState = WindowState.Minimized;
    }
    private void Exit(object sender, RoutedEventArgs e) => Close();
    private void ShowWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Run(() => RefreshDisplay());
    }

    internal bool RefreshDisplay()
    {
        var next = detect();
        if (next.Key == profile.Key) return false;
        profile = next;
        group = store.Get(profile.Key);
        Refresh();
        Status.Text = $"已切换至{profile.Mode}";
        if (store.Ask && group.Slots.Any(s => s.Items != null))
        {
            Status.Text += "，是否恢复布局？";
            tray?.Notify(Status.Text + " 点击查看并确认。");
        }
        return true;
    }

    private void Refresh()
    {
        refreshing = true;
        Modes.Children.Clear();
        string[] modes = ["笔记本", "外接显示器", "双屏复制", "双屏扩展"];
        string[] glyphs = ["\uE770", "\uE7F4", "\uE8C8", "\uE7F8"];
        for (int i = 0; i < modes.Length; i++)
        {
            bool on = modes[i] == profile.Mode;
            var tab = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            tab.Children.Add(new TextBlock
            {
                Text = glyphs[i],
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 25,
                Foreground = on ? Brushes.OrangeRed : Brushes.Silver,
                Margin = new Thickness(0, 1, 14, 0)
            });
            tab.Children.Add(new TextBlock
            {
                Text = modes[i],
                Foreground = on ? Brushes.White : Brushes.Silver,
                FontSize = 19,
                FontWeight = on ? FontWeights.Bold : FontWeights.Normal
            });
            Modes.Children.Add(new Border
            {
                Child = tab,
                Width = 189,
                Height = 87,
                BorderThickness = new Thickness(0, 0, 0, 3),
                BorderBrush = on ? Brushes.OrangeRed : Brushes.Transparent,
                Background = on ? new LinearGradientBrush(Colors.Transparent, Color.FromArgb(45, 255, 30, 10), 90) : Brushes.Transparent,
                ToolTip = "自动识别当前显示模式。按 Win + P 切换。"
            });
        }
        Resolution.Text = $"{profile.Primary.Width} × {profile.Primary.Height}   /   {profile.Ratio}";
        Slots.ItemsSource = group.Slots.Select((s, i) => new
        {
            Index = i,
            Number = (i + 1).ToString("00"),
            s.Name,
            Info = s.Items == null ? "保存当前桌面" : $"{s.Items.Count} 个图标"
        }).ToList();
        Slots.SelectedIndex = group.Selected;
        Slots.ScrollIntoView(Slots.SelectedItem);
        Switch.Background = store.Ask ? (Brush)FindResource("Paint") : Brushes.DimGray;
        Knob.HorizontalAlignment = store.Ask ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        UndoButton.IsEnabled = group.History.Any(IsDesktopAction);
        HistoryButton.IsEnabled = group.History.Count > 0;
        refreshing = false;
        Preview();
    }

    private void Preview()
    {
        Selection.Text = Current.Name;
        Details.Text = Current.Saved is DateTime time ? $"保存于  {time:yyyy-MM-dd  HH:mm}" :
            Current.Items == null ? "尚未保存" : "导入自旧版，恢复前请核对屏幕配置";
        Empty.Visibility = Current.Items == null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = "空白布局  ·  点击「保存当前布局」创建存档";
        RestoreButton.IsEnabled = Current.Items != null;
        Map.Children.Clear();
        double scale = Math.Min(Map.Width / profile.Width, Map.Height / profile.Height);
        double x = (Map.Width - profile.Width * scale) / 2, y = (Map.Height - profile.Height * scale) / 2;
        if (profile.Screens.Length > 1)
            foreach (var screen in profile.Screens)
            {
                var area = new Border
                {
                    Width = screen.Width * scale,
                    Height = screen.Height * scale,
                    BorderBrush = Brushes.Silver,
                    BorderThickness = new Thickness(1)
                };
                Canvas.SetLeft(area, x + (screen.X - profile.Left) * scale);
                Canvas.SetTop(area, y + (screen.Y - profile.Top) * scale);
                Map.Children.Add(area);
            }
        if (Current.Items == null) return;
        foreach (var item in Current.Items)
        {
            double size = Math.Clamp(48 * scale, 6, 22);
            var color = (item.Name.Length % 4) switch
            {
                0 => Colors.LightSkyBlue,
                1 => Colors.Gold,
                2 => Colors.MediumTurquoise,
                _ => Colors.LightSteelBlue
            };
            var marker = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(3),
                Background = new LinearGradientBrush(Colors.WhiteSmoke, color, 90),
                ToolTip = item.Name
            };
            Canvas.SetLeft(marker, x + item.X * scale);
            Canvas.SetTop(marker, y + item.Y * scale);
            Map.Children.Add(marker);
        }
    }

    private void Change(Action<LayoutGroup> edit, bool? ask = null)
    {
        var next = new LayoutGroup { Slots = [.. group.Slots], Selected = group.Selected, History = [.. group.History] };
        edit(next);
        store.Save(profile.Key, next, ask ?? store.Ask);
        group = next;
        Refresh();
    }

    private void SelectSlot(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing || Slots.SelectedIndex < 0) return;
        int index = Slots.SelectedIndex;
        Run(() => Change(g => g.Selected = index));
        if (group.Selected != index) Refresh();
    }
    private void ToggleAsk(object sender, RoutedEventArgs e) => Run(() => Change(_ => { }, !store.Ask));
    private void AddSlot(object sender, RoutedEventArgs e) => Run(() => Change(g =>
    {
        g.Slots.Add(new($"布局 {g.Slots.Count + 1}"));
        g.Selected = g.Slots.Count - 1;
    }));
}
