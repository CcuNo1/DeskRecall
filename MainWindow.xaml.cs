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

    internal MainWindow(LayoutStore store, IDesktop desktop, Func<DisplayProfile> detect, bool useTray = true,
        Func<DisplayProfile, List<ScreenInfo>>? screens = null)
    {
        this.store = store;
        this.desktop = desktop;
        this.detect = detect;
        readScreens = screens ?? ScreenInfo.Read;
        profile = detect();
        LoadPanels();
        viewed = profile;
        selectedTab = OutputTab;
        group = store.Get(profile.Key);
        InitializeComponent();
        Tag = store.Pulse ? "Pulse" : "Arc";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .95);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .95);
        SizeChanged += (_, e) => ResizeSurface(e.NewSize);
        StateChanged += (_, _) =>
        {
            MaxButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        };
        if (useTray) SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(this)!;
            source.AddHook(WindowBounds.Hook);
            tray = new DesktopTray(source);
            tray.Open += ShowWindow;
            tray.Menu += TrayMenu;
            tray.DisplayChanged += () => { timer.Stop(); timer.Start(); };
        };
        Closed += (_, _) => { timer.Stop(); tray?.Dispose(); };
        timer.Tick += (_, _) => { timer.Stop(); Run(() => RefreshDisplay(true)); };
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
        catch (Exception ex) { Notice("操作未完成", ex.Message); }
    }
    internal void ResizeSurface(Size size)
    {
        double zoom = Math.Clamp(Math.Min(size.Width / 1390, size.Height / 932), .48, 1.35);
        Zoom.ScaleX = Zoom.ScaleY = zoom;
    }
    private bool Confirm(string question, string verb = "确认") =>
        new PanelDialog(verb, question, verb) { Owner = this }.ShowDialog() == true;
    private void Notice(string heading, string message)
    {
        var dialog = new PanelDialog(heading, message, "知道了") { Owner = this };
        dialog.Cancel.Visibility = Visibility.Collapsed;
        dialog.ShowDialog();
    }
    private void PreviewResized(object sender, SizeChangedEventArgs e)
    {
        if (Map == null || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        Map.Width = e.NewSize.Width;
        Map.Height = e.NewSize.Height;
        Preview();
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleSize(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void ToggleSize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Minimize(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }
    private void Exit(object sender, RoutedEventArgs e)
    {
        if (store.CloseToTray && tray?.Available == true) Hide();
        else Close();
    }
    internal void ShowWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Run(() => RefreshDisplay(true));
    }

    internal bool RefreshDisplay(bool refreshPanels = false)
    {
        var next = detect();
        if (next.Key == profile.Key)
        {
            if (refreshPanels)
            {
                bool wasLive = Live;
                profile = next;
                LoadPanels();
                if (wasLive)
                {
                    viewed = profile;
                    selectedTab = OutputTab;
                }
                Refresh();
            }
            return false;
        }
        profile = next;
        LoadPanels();
        viewed = profile;
        selectedTab = OutputTab;
        group = store.Get(profile.Key);
        Refresh();
        Status.Text = $"已切换至{Labels[OutputTab]}";
        if (store.Ask && group.Slots.Any(s => s.Items != null && !s.NeedsResave))
        {
            Status.Text += "，是否恢复布局？";
            tray?.Notify(Status.Text + " 点击查看并确认。");
        }
        return true;
    }

    private void Refresh()
    {
        Tag = store.Pulse ? "Pulse" : "Arc";
        refreshing = true;
        Slots.ItemsSource = group.Slots.Select((s, i) => new
        {
            Index = i,
            Number = (i + 1).ToString("00"),
            s.Name,
            Editable = Live,
            Info = s.NeedsResave ? "旧存档 · 需重存" :
                s.Items == null ? (Live ? "保存当前桌面" : "尚未保存") : $"{s.Items.Count} 个图标"
        }).ToList();
        Slots.SelectedIndex = group.Selected;
        Slots.ScrollIntoView(Slots.SelectedItem);
        Switch.Background = store.Ask ? (Brush)FindResource("Paint") : Brushes.DimGray;
        Knob.HorizontalAlignment = store.Ask ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        UndoButton.IsEnabled = Live && group.History.Any(IsDesktopAction);
        HistoryButton.IsEnabled = Live && group.History.Count > 0;
        refreshing = false;
        Preview();
        RenderTabs();
    }

    private void Preview()
    {
        Selection.Text = Current.Name;
        Details.Text = Current.Saved is DateTime time ? $"保存于  {time:yyyy-MM-dd  HH:mm}" :
            Current.Items == null ? "尚未保存" : "导入自旧版，恢复前请核对屏幕配置";
        if (Current.NeedsResave) Details.Text = "旧存档缺少完整标识，请摆好图标后重新保存";
        RestoreLabel.Text = Current.NeedsResave ? "另存当前桌面" : "恢复布局";
        Empty.Visibility = Current.Items == null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = Live ? "空白布局  ·  点击「保存当前布局」创建存档" :
            $"{Labels[selectedTab]}  ·  请先切换显示模式再保存";
        if (!Live && Current.Items == null && selectedTab < 2 && panels[selectedTab] is { } info)
            Details.Text = $"{info.Model}  ·  {info.Resolution}  ·  {info.Source}";
        RestoreButton.IsEnabled = Live && Current.Items != null;
        Map.Children.Clear();
        if (viewed == null) return;
        var preview = viewed;
        double scale = Math.Min(Map.Width / preview.Width, Map.Height / preview.Height);
        double x = (Map.Width - preview.Width * scale) / 2, y = (Map.Height - preview.Height * scale) / 2;
        if (preview.Screens.Length > 1)
            foreach (var screen in preview.Screens)
            {
                var area = new Border
                {
                    Width = screen.Width * scale,
                    Height = screen.Height * scale,
                    BorderBrush = Brushes.Silver,
                    BorderThickness = new Thickness(1)
                };
                Canvas.SetLeft(area, x + (screen.X - preview.Left) * scale);
                Canvas.SetTop(area, y + (screen.Y - preview.Top) * scale);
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
                ToolTip = item.ParsingName == null ? $"旧存档 · 坐标 ({item.X}, {item.Y})" :
                    item.Name + "\n" + item.ParsingName + (item.ShortcutTarget is string target ? "\n目标  " + target : "")
            };
            Canvas.SetLeft(marker, x + item.X * scale);
            Canvas.SetTop(marker, y + item.Y * scale);
            Map.Children.Add(marker);
        }
    }

    private void Change(Action<LayoutGroup> edit, bool? ask = null)
    {
        if (!Live) return;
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
        if (!Live)
        {
            group.Selected = index;
            Preview();
            return;
        }
        Run(() =>
        {
            var next = new LayoutGroup { Slots = group.Slots, History = group.History, Selected = index };
            store.Save(profile.Key, next, store.Ask);
            group = next;
            Preview();
        });
        if (group.Selected != index) Refresh();
    }
    private void ToggleAsk(object sender, RoutedEventArgs e) => Run(() =>
    {
        store.Save(profile.Key, store.Get(profile.Key), !store.Ask);
        Refresh();
    });
    private void AddSlot(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Live || RefreshDisplay()) return;
        var owner = group;
        var dialog = new PanelDialog("新增布局", "输入布局名称，或按回车使用默认名称。", "创建布局") { Owner = this };
        dialog.EditName(group.NextName());
        if (dialog.ShowDialog() != true || owner != group || RefreshDisplay()) return;
        var name = dialog.Input.Text.Trim();
        Change(g =>
        {
            g.Slots.Add(new Slot(name) { IsPlaceholder = false });
            g.Selected = g.Slots.Count - 1;
        });
        Status.Text = $"已创建「{name}」，点击「保存当前布局」记录图标位置。";
    });
}
