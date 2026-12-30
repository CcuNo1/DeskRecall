using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace DesktopLayoutAssistant;

public partial class MainWindow
{
    private static readonly string[] Labels = ["屏幕 1", "屏幕 2", "双屏复制", "双屏扩展"];
    private readonly Func<DisplayProfile, List<ScreenInfo>> readScreens;
    private readonly ScreenInfo?[] panels = new ScreenInfo?[2];
    private int selectedTab;
    private int OutputTab => TabFor(profile);
    private DisplayProfile? viewed;
    private bool Supported => profile.Screens.Length <= 2 && profile.Targets.Count(c => c == ',') < 2;
    private bool Live => ReferenceEquals(viewed, profile) && selectedTab == OutputTab && Supported;

    private int TabFor(DisplayProfile p)
    {
        if (p.Screens.Length > 1) return 3;
        if (p.Mode == "双屏复制") return 2;
        int index = Array.FindIndex(panels, m => m?.Device == p.Primary.DeviceName);
        if (index >= 0) return index;
        if (panels.All(p => p != null) && !ReferenceEquals(p, profile)) return -1;
        return ScreenInfo.Number(p.Primary.DeviceName) == 2 ? 1 : 0;
    }

    private void LoadPanels()
    {
        var found = readScreens(profile);
        Array.Clear(panels);
        // Prefer Windows DISPLAY1 and DISPLAY2, but preserve the real ID in
        // the tooltip when the driver uses other numbers, e.g. DISPLAY4.
        foreach (var device in found.OrderBy(s => ScreenInfo.Number(s.Device) is 1 or 2 ? 0 : 1))
        {
            int index = ScreenInfo.Number(device.Device) - 1;
            if (index is < 0 or > 1 || panels[index] != null)
                index = Array.IndexOf(panels, null);
            if (index >= 0) panels[index] = device;
        }
        foreach (var old in store.Profiles.Reverse().Where(p => p.Screens.Length == 1 && p.Mode != "双屏复制"))
        {
            var m = old.Primary;
            if (panels.Any(p => p?.Device == m.DeviceName)) continue;
            int index = ScreenInfo.Number(m.DeviceName) - 1;
            if (index is < 0 or > 1) index = Array.IndexOf(panels, null);
            if (index >= 0) panels[index] ??= new ScreenInfo(m.DeviceName, "型号未知", m.Width, m.Height, 0, false, "未检测到 · 上次存档");
        }
    }

    private void Browse(int tab)
    {
        if (RefreshDisplay()) return;
        selectedTab = tab;
        viewed = tab == OutputTab ? profile : store.Profiles
            .Where(p => TabFor(p) == tab && p.Screens.Length <= 2)
            .OrderByDescending(p => store.Get(p.Key).Slots.Max(s => s.Saved))
            .FirstOrDefault();
        // A preview uses a separate selection, never the saved group's selection.
        if (Live) group = store.Get(profile.Key);
        else if (viewed != null)
        {
            var saved = store.Get(viewed.Key);
            group = new LayoutGroup { Slots = saved.Slots, Selected = saved.Selected };
        }
        else group = new LayoutGroup();
        Status.Text = Live ? "" : $"正在查看{Labels[tab]}。按 Win + P 切换实际输出后可保存或恢复。";
        Refresh();
    }

    private ToolTip InfoCard(int tab)
    {
        var content = new StackPanel();
        void Line(string text, bool heading = false)
        {
            content.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = heading ? 16 : 14,
                LineHeight = 24,
                FontWeight = heading ? FontWeights.Bold : FontWeights.Normal,
                Foreground = heading ? Brushes.White : Brushes.LightGray,
                Margin = new Thickness(0, heading ? 4 : 0, 0, 4)
            });
        }
        for (int i = 0; i < 2; i++)
        {
            if (tab < 2 && tab != i) continue;
            var panel = panels[i];
            Line($"{Labels[i]}    {panel?.Id}", true);
            if (panel == null) { Line("未检测到此屏幕，暂无设备信息"); continue; }
            Line($"{panel.Model}   ·   {panel.Source}");
            Line($"分辨率   {panel.Resolution}      比例   {panel.Ratio}");
            Line($"刷新率   {panel.Rate}");
        }
        if (tab >= 2) Line(tab == 2 ? "复制模式下，两屏显示相同的桌面。" : "扩展模式下，两屏布局一起保存。");
        return new ToolTip
        {
            Content = content,
            Background = new SolidColorBrush(Color.FromRgb(24, 25, 29)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(227, 52, 35)),
            BorderThickness = new Thickness(3, 1, 1, 1),
            Padding = new Thickness(17, 9, 17, 10),
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4
        };
    }

    private void RenderTabs()
    {
        Modes.Children.Clear();
        for (int i = 0; i < 4; i++)
        {
            int tab = i;
            bool selected = i == selectedTab;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = new System.Windows.Shapes.Path
            {
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(0, 2, 13, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Stroke = selected ? Brushes.OrangeRed : Brushes.Silver,
                Data = Geometry.Parse(i switch
                {
                    2 => "M1 1H18V14H1Z M21 6H25V20H8V17",
                    3 => "M1 1H11V15H1Z M15 1H25V15H15Z M3 19H9 M17 19H23",
                    _ => "M1 1H24V16H1Z M12.5 16V20 M7 20H18"
                })
            };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = Labels[i],
                FontSize = 19,
                Foreground = selected ? Brushes.White : Brushes.Silver
            });
            var button = new Button
            {
                Width = 184,
                Height = 84,
                Content = row,
                ToolTip = InfoCard(i),
                Background = selected ? new LinearGradientBrush(Colors.Transparent, Color.FromArgb(52, 255, 30, 10), 90) : Brushes.Transparent
            };
            AutomationProperties.SetName(button, Labels[i]);
            ToolTipService.SetInitialShowDelay(button, 250);
            ToolTipService.SetShowDuration(button, 30000);
            button.Click += (_, _) => Run(() => Browse(tab));
            Modes.Children.Add(new Border
            {
                Child = button,
                BorderThickness = new Thickness(0, 0, 0, 3),
                BorderBrush = selected ? Brushes.OrangeRed : Brushes.Transparent
            });
        }
        OutputName.Text = $"当前输出   {Labels[OutputTab]}";
        Resolution.Text = $"{profile.Primary.Width} × {profile.Primary.Height}   /   {profile.Ratio}";
        ModeLabel.Text = Live ? "精确恢复" : viewed == null ? $"{Labels[selectedTab]}   /   仅查看" :
            $"{Labels[selectedTab]}   /   存档 {viewed.Width} × {viewed.Height}   /   仅查看";
        if (!Supported)
            ModeLabel.Text = "当前最多支持两块屏幕，已暂停桌面操作";
        SaveButton.IsEnabled = AddButton.IsEnabled = ArrangeButton.IsEnabled = Live;
    }
}
