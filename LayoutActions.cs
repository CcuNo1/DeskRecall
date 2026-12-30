using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DesktopLayoutAssistant;

public partial class MainWindow
{
    private void SlotMenu(object sender, RoutedEventArgs e)
    {
        if (!Live) return;
        var button = (Button)sender;
        int index = (int)button.Tag;
        var owner = group;
        var menu = new ContextMenu();
        Add(menu, "重命名", () =>
        {
            var name = Microsoft.VisualBasic.Interaction.InputBox("请输入布局名称", "DeskRecall", owner.Slots[index].Name).Trim();
            if (name.Length > 0 && owner == group) Change(g => g.Slots[index] = g.Slots[index] with { Name = name });
        });
        Add(menu, "删除布局", () =>
        {
            if (Confirm($"删除「{owner.Slots[index].Name}」？") && owner == group)
                Change(g =>
                {
                    Keep(g, g.Slots[index], "删除前");
                    g.Slots.RemoveAt(index);
                    if (g.Slots.Count == 0) g.Slots.Add(new("空白布局"));
                    g.Selected = Math.Min(g.Selected > index ? g.Selected - 1 : g.Selected, g.Slots.Count - 1);
                });
        });
        Popup(menu, button);
    }

    private static void Keep(LayoutGroup g, Slot slot, string reason)
    {
        if (slot.Items == null) return;
        g.History.Insert(0, new(reason, slot.Items, DateTime.Now));
        if (g.History.Count > 10) g.History.RemoveAt(10);
    }

    private List<DesktopIcon> Snapshot()
    {
        var items = desktop.ReadItems();
        if (items.Count == 0) throw new InvalidOperationException("没有读到图标，已取消操作。");
        if (RefreshDisplay()) throw new InvalidOperationException("显示器已经改变，请重新选择布局。");
        return items;
    }

    private void SaveLayout(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Live || RefreshDisplay()) return;
        var owner = group;
        if (Current.Items != null && !Confirm($"覆盖「{Current.Name}」？原布局会保留在历史记录中。")) return;
        if (owner != group || RefreshDisplay()) return;
        var items = Snapshot();
        Change(g =>
        {
            Keep(g, Current, "覆盖前");
            g.Slots[g.Selected] = new(Current.Name == "空白布局" ? $"布局 {g.Selected + 1}" : Current.Name, items, DateTime.Now);
        });
        Status.Text = $"已保存 {items.Count} 个图标";
    });

    private void RestoreLayout(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Live || RefreshDisplay() || Current.Items == null) return;
        Apply(Current, "恢复前");
    });

    private void Apply(Slot slot, string reason)
    {
        if (!Live) return;
        var owner = group;
        if (slot.Saved == null && !Confirm("旧版存档未记录完整屏幕配置。确认原分辨率和缩放与当前一致，并恢复？")) return;
        if (group != owner || RefreshDisplay()) return;
        var items = slot.Items!;
        if (items.Any(i => i.X < 0 || i.Y < 0 || i.X >= profile.Width || i.Y >= profile.Height))
            throw new InvalidOperationException("存档坐标超出当前桌面范围，已取消恢复。");
        var before = Snapshot();
        Change(g => Keep(g, new("", before), reason));
        var result = desktop.Restore(items);
        Status.Text = $"已请求恢复 {result.Restored} 个图标，跳过 {result.Missing} 个缺失图标";
    }

    private void Undo(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Live || RefreshDisplay()) return;
        var entry = group.History.FirstOrDefault(IsDesktopAction);
        if (entry != null) Apply(entry, "撤回前");
    });
    private static bool IsDesktopAction(Slot s) => s.Name is "恢复前" or "整理前" or "撤回前";
    private void History(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var owner = group;
        foreach (var entry in group.History)
            Add(menu, $"{entry.Saved:MM-dd HH:mm:ss}    {entry.Name}  ·  {entry.Items!.Count} 个图标", () =>
            {
                if (owner == group && Confirm("将这份记录恢复到当前桌面？") && owner == group) Apply(entry, "恢复前");
            });
        Popup(menu, HistoryButton);
    }

    private void Arrange(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        Add(menu, "按系统默认方式整理", ArrangeDesktop);
        Popup(menu, (Button)sender);
    }
    private void ArrangeDesktop()
    {
        var owner = group;
        if (!Live || !Confirm("即将重新排列桌面图标。继续吗？") || owner != group || RefreshDisplay()) return;
        var before = Snapshot();
        Change(g => Keep(g, new("", before), "整理前"));
        desktop.Arrange();
        Status.Text = "已请求系统整理，可以按 Ctrl + Z 撤回";
    }

    private void Add(ContextMenu menu, string label, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        item.Click += (_, _) => Run(action);
        menu.Items.Add(item);
    }

    private static void Popup(ContextMenu menu, Button? button = null)
    {
        menu.PlacementTarget = button;
        menu.Placement = button == null ? PlacementMode.MousePoint : PlacementMode.Bottom;
        menu.IsOpen = true;
    }
    private void OpenFolder()
    {
        Directory.CreateDirectory(store.DirectoryPath);
        Process.Start(new ProcessStartInfo(store.DirectoryPath) { UseShellExecute = true });
    }
    private void TrayMenu()
    {
        var menu = new ContextMenu();
        Add(menu, "打开布局助手", ShowWindow);
        Add(menu, "恢复当前布局", () => { if (!Live || RefreshDisplay()) return; ShowWindow(); RestoreLayout(this, new()); }, Live && Current.Items != null);
        Add(menu, "自动整理…", () => { ShowWindow(); ArrangeDesktop(); }, Live);
        Add(menu, "撤回上一步", () => { ShowWindow(); Undo(this, new()); }, UndoButton.IsEnabled);
        Add(menu, "切屏时询问恢复" + (store.Ask ? " ✓" : ""), () => ToggleAsk(this, new()));
        Add(menu, "打开布局数据文件夹", OpenFolder);
        Add(menu, "退出", Close);
        Popup(menu);
    }
    private void Options(object sender, RoutedEventArgs e) => Run(() =>
    {
        var menu = new ContextMenu();
        Add(menu, "打开布局数据文件夹", OpenFolder);
        Add(menu, "导入旧版存档…", () =>
        {
            var entries = new ContextMenu();
            var owner = group;
            foreach (var slot in store.Legacy(profile))
                Add(entries, $"{slot.Name}   ·   {slot.Items!.Count} 个图标", () =>
                {
                    if (owner != group || RefreshDisplay()) return;
                    Change(g => { g.Slots.Add(slot); g.Selected = g.Slots.Count - 1; });
                    Status.Text = "已复制旧存档，未移动图标";
                });
            if (entries.Items.Count == 0) Add(entries, "未找到旧版存档", () => { }, false);
            Popup(entries, (Button)sender);
        }, Live);
        Popup(menu, (Button)sender);
    });
}
