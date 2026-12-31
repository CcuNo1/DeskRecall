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
        var menu = Menu();
        Add(menu, "重命名", () =>
        {
            var dialog = new PanelDialog("重命名布局", "为这份桌面布局起一个容易辨认的名字。", "保存名称") { Owner = this };
            dialog.EditName(owner.Slots[index].Name);
            if (dialog.ShowDialog() == true && owner == group && !RefreshDisplay())
                Change(g => g.Slots[index] = g.Slots[index] with { Name = dialog.Input.Text.Trim(), IsPlaceholder = false });
        });
        Add(menu, "删除布局", () =>
        {
            if (Confirm($"删除「{owner.Slots[index].Name}」？", "删除布局") && owner == group)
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
        if (Current.Items != null && !Confirm($"覆盖「{Current.Name}」？原布局会保留在历史记录中。", "覆盖存档")) return;
        if (owner != group || RefreshDisplay()) return;
        var items = Snapshot().ConvertAll(IconLayoutService.WithMetadata);
        Change(g =>
        {
            Keep(g, Current, "覆盖前");
            g.Slots[g.Selected] = new(Current.IsPlaceholder ? $"布局 {g.Selected + 1}" : Current.Name, items, DateTime.Now);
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
        if (slot.NeedsResave)
        {
            var dialog = new PanelDialog("另存当前桌面",
                "旧存档缺少完整路径，无法可靠恢复。请先把图标摆好，再为当前桌面输入新布局名称。旧存档会保留。", "另存为新布局") { Owner = this };
            dialog.EditName(group.NextName());
            if (dialog.ShowDialog() != true || owner != group || RefreshDisplay()) return;
            var snapshot = Snapshot().ConvertAll(IconLayoutService.WithMetadata);
            Change(g =>
            {
                g.Slots.Add(new(dialog.Input.Text.Trim(), snapshot, DateTime.Now));
                g.Selected = g.Slots.Count - 1;
            });
            Status.Text = $"已另存至「{Current.Name}」，原存档已保留";
            return;
        }
        if (slot.Saved == null && !Confirm("旧版存档未记录完整屏幕配置。确认原分辨率和缩放与当前一致，并恢复？")) return;
        if (group != owner || RefreshDisplay()) return;
        var items = slot.Items!;
        var before = Snapshot();
        var spacing = desktop.Spacing();
        var plan = RestorePlan.Build(profile, items, before, spacing);
        var stages = plan.Stages(before);
        var after = before;
        if (stages.Any(stage => stage.Count != 0))
        {
            Change(g => Keep(g, new("", before), reason));
            try
            {
                after = plan.Execute(desktop, before, stages, Snapshot);
            }
            catch (Exception ex)
            {
                Status.Text = "恢复已停止，可按 Ctrl + Z 撤回";
                Notice("恢复已停止", ex.Message + "\n\n已保留操作前的桌面记录，可按 Ctrl + Z 撤回。");
                return;
            }
        }
        var actual = after.ToDictionary(i => i.Identity, StringComparer.OrdinalIgnoreCase);
        bool InPlace(DesktopIcon i) => actual.TryGetValue(i.Identity, out var now) && now.X == i.X && now.Y == i.Y;
        int aligned = plan.Originals.Count(InPlace);
        int extrasMoved = DesktopGrid.Moved(plan.Extras, before);
        var failed = plan.Originals.Concat(plan.Extras).Where(i => !InPlace(i)).ToList();
        Status.Text = $"原图标归位 {aligned}/{plan.Originals.Count}，缺失 {plan.Missing}，新增图标移位 {extrasMoved}";
        if (failed.Count > 0)
        {
            Status.Text = $"仍有 {failed.Count} 个图标未到位。可按 Ctrl + Z 撤回";
            string Detail(DesktopIcon i)
            {
                var pos = actual[i.Identity];
                return $"{i.FileName}   ({pos.X}, {pos.Y}) → ({i.X}, {i.Y})";
            }
            Notice("部分图标未到位", $"原图标归位 {aligned}/{plan.Originals.Count}。请检查 Windows 桌面的自动排列和网格对齐设置。\n\n实际位置 → 目标位置\n" +
                string.Join("\n", failed.Select(Detail)));
        }
    }

    private void Undo(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Live || RefreshDisplay()) return;
        var entry = group.History.FirstOrDefault(IsDesktopAction);
        if (entry != null) Apply(entry, "撤回前");
    });
    private static bool IsDesktopAction(Slot s) => !s.NeedsResave && s.Name is ("恢复前" or "整理前" or "撤回前");
    private void History(object sender, RoutedEventArgs e)
    {
        var menu = Menu();
        var owner = group;
        foreach (var entry in group.History)
            Add(menu, $"{entry.Saved:MM-dd HH:mm:ss}    {entry.Name}  ·  {entry.Items!.Count} 个图标{(entry.NeedsResave ? " · 旧版" : "")}", () =>
            {
                if (owner == group && (entry.NeedsResave || Confirm("将这份记录恢复到当前桌面？")) && owner == group) Apply(entry, "恢复前");
            });
        Popup(menu, HistoryButton);
    }

    private void Arrange(object sender, RoutedEventArgs e)
    {
        var menu = Menu();
        Add(menu, "紧凑排列", () => ArrangeDesktop(false));
        Add(menu, "按名称排列", () => ArrangeDesktop(true));
        Popup(menu, (Button)sender);
    }
    private void ArrangeDesktop(bool alphabetical = false)
    {
        var owner = group;
        if (!Live || RefreshDisplay()) return;
        var before = Snapshot();
        var plan = DesktopGrid.Plan(profile, before, desktop.Spacing(), alphabetical);
        int count = DesktopGrid.Moved(before, plan);
        if (count == 0)
        {
            Status.Text = "当前桌面已符合所选排列，无需移动。";
            return;
        }
        var title = alphabetical ? "按名称排列" : "紧凑排列";
        if (!Confirm($"预计移动 {count} 个图标，按列从上到下填满空位。每块屏幕独立排列，完成后可用 Ctrl + Z 撤回。", title)
           || owner != group || !Live || RefreshDisplay()) return;
        if (!Snapshot().SequenceEqual(before)) throw new InvalidOperationException("桌面已发生变化，请重新整理。");
        ApplyArrangement(before, plan);
    }
    internal void ApplyArrangement(List<DesktopIcon> before, List<DesktopIcon> plan)
    {
        Change(g => Keep(g, new("", before), "整理前"));
        desktop.MoveItems(before, plan);
        var after = desktop.ReadItems();
        var moved = DesktopGrid.Moved(before, after);
        var unmatched = DesktopGrid.Moved(plan, after);
        Status.Text = $"实际移动 {moved} 个图标，{unmatched} 个未到位。可按 Ctrl + Z 撤回";
        if (moved == 0 || unmatched > 0)
            Notice("整理结果", $"实际移动 {moved} 个图标，{unmatched} 个位置与计划不符。请检查桌面右键菜单「查看」中的自动排列和网格对齐。");
    }

    private ContextMenu Menu() => new() { Style = (Style)FindResource("PopupMenu") };
    private void Add(ContextMenu menu, string label, Action action, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = label,
            IsEnabled = enabled,
            Style = (Style)FindResource("Choice"),
            Tag = label switch
            {
                "重命名" => "\uE70F",
                "删除布局" => "\uE74D",
                "退出" => "\uE8BB",
                "紧凑排列" => "\uE80A",
                "按名称排列" => "\uE8CB",
                "打开布局数据文件夹" => "\uE8B7",
                _ => "\uE8A7"
            }
        };
        if (label is "删除布局" or "退出") item.Foreground = System.Windows.Media.Brushes.Salmon;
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
        var menu = Menu();
        Add(menu, "打开布局助手", ShowWindow);
        Add(menu, Current.NeedsResave ? "另存当前桌面…" : "恢复当前布局", () => { if (!Live || RefreshDisplay()) return; ShowWindow(); RestoreLayout(this, new()); }, Live && Current.Items != null);
        Add(menu, "自动整理…", () => { ShowWindow(); ArrangeDesktop(); }, Live);
        Add(menu, "撤回上一步", () => { ShowWindow(); Undo(this, new()); }, UndoButton.IsEnabled);
        Add(menu, "切屏时询问恢复" + (store.Ask ? " ✓" : ""), () => ToggleAsk(this, new()));
        Add(menu, "打开布局数据文件夹", OpenFolder);
        Add(menu, "退出", Close);
        Popup(menu);
    }
    private void Options(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new PanelDialog("设置", "将鼠标移到两张样品卡上体验动效，点击选择，保存后应用。", "保存设置") { Owner = this };
        dialog.Settings(store);
        dialog.Folder.Click += (_, _) => Run(OpenFolder);
        dialog.Import.IsEnabled = Live;
        dialog.Import.Click += (_, _) => Run(() =>
        {
            var entries = Menu();
            var owner = group;
            foreach (var slot in store.Legacy(profile))
                Add(entries, $"{slot.Name}   ·   {slot.Items!.Count} 个图标", () =>
                {
                    if (!Live || owner != group || RefreshDisplay()) return;
                    Change(g => { g.Slots.Add(slot); g.Selected = g.Slots.Count - 1; });
                    Status.Text = "已复制旧存档，未移动图标";
                });
            if (entries.Items.Count == 0) Add(entries, "未找到旧版存档", () => { }, false);
            Popup(entries, dialog.Import);
        });
        if (dialog.ShowDialog() != true) return;
        store.Preferences(dialog.Pulse.IsChecked == true, dialog.Tray.IsChecked == true, dialog.Ask.IsChecked == true);
        Refresh();
        Status.Text = store.Pulse ? "已应用脉冲动效" : "已应用弧光动效";
    });
}
