using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopLayoutAssistant;

internal sealed class MemoryDesktop : IDesktop
{
    public bool PushNeighbourOnce;
    public List<DesktopIcon> Items = Enumerable.Range(0, 23)
        .Select(i => new DesktopIcon($"Demo {i}", 0, i < 18 ? 60 + 132 * (i / 9) : 2420, 55 + 144 * (i % 9), $"test:demo{i}")).ToList();
    public List<DesktopIcon> ReadItems() => [.. Items];
    public void MoveItems(List<DesktopIcon> before, List<DesktopIcon> moves)
    {
        if (!Items.SequenceEqual(before)) throw new InvalidOperationException();
        foreach (var move in moves)
        {
            int index = Items.FindIndex(i => i.Identity.Equals(move.Identity, StringComparison.OrdinalIgnoreCase));
            Items[index] = Items[index] with { X = move.X, Y = move.Y };
        }
        if (PushNeighbourOnce && moves.Count > 0)
        {
            PushNeighbourOnce = false;
            Items[1] = Items[1] with { X = Items[1].X + 5 * Spacing().Width };
        }
    }
    public (int Width, int Height) Spacing() => (132, 144);
}

internal static class Checks
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void CheckConflicts()
    {
        var profile = new DisplayProfile("单屏", [new("one", 0, 0, 600, 400, true, 96)], "one");
        profile.WorkAreas["one"] = new(0, 0, 600, 300);
        DesktopIcon Icon(string name, int x, int y) => new(name, 0, x * 100 + 10, y * 100 + 5);
        List<DesktopIcon> saved = [Icon("A", 0, 0), Icon("B", 1, 0), Icon("deleted", 2, 0)];
        List<DesktopIcon> current = [Icon("A", 0, 1), Icon("B", 1, 1), Icon("extra", 0, 0),
            Icon("extra2", 1, 0), Icon("unaffected", 2, 1)];
        var plan = RestorePlan.Build(profile, saved, current, (100, 100));
        Check(plan.Missing == 1 && plan.Originals.SequenceEqual(saved.Take(2)), "reserve original positions");
        Check(plan.Extras.Contains(Icon("extra", 0, 1)) && plan.Extras.Contains(Icon("extra2", 1, 1)) &&
              plan.Extras.Contains(Icon("unaffected", 2, 1)), "nearest spaces, stable unaffected extra, deleted gap");
        var simulated = new MemoryDesktop { Items = [.. current] };
        var phases = plan.Stages(current);
        Check(phases.Select(s => s.Count).SequenceEqual([2, 2, 2]), "clear, restore, settle");
        foreach (var move in phases.SelectMany(s => s))
        {
            if (simulated.Items.Any(i => i.X == move.X && i.Y == move.Y)) throw new Exception("occupied target");
            simulated.MoveItems(simulated.ReadItems(), [move]);
        }
        Check(simulated.Items.Count == current.Count &&
              RestorePlan.Build(profile, saved, simulated.Items, (100, 100)).Stages(simulated.Items).All(s => s.Count == 0),
              "two cycles resolved without writing an occupied position, repeat is stable");
        var deleted = RestorePlan.Build(profile, saved, [saved[0], saved[1], Icon("new", 2, 0)], (100, 100));
        Check(deleted.Extras.Single() == Icon("new", 2, 1), "vacate missing icon's reserved space");
        var near = RestorePlan.Build(profile, [saved[0]], [Icon("A", 4, 2), new("new", 0, 12, 7)], (100, 100));
        Check(near.Extras.Single().X > 50 || near.Extras.Single().Y > 50, "near-grid collision");
        List<DesktopIcon> offset = [Icon("A", 0, 1), new("new", 0, 12, 7)];
        var swap = RestorePlan.Build(profile, [saved[0]], offset, (100, 100)).Stages(offset).SelectMany(s => s).ToList();
        Check(swap.Count == 3 && swap[0].Name == "new" &&
              swap[1] == saved[0], "clear off-grid blocker before swapping");
        var dual = new DisplayProfile("双屏扩展",
            [new("left", -300, 0, 300, 300, false, 96), new("right", 0, 0, 300, 300, true, 96)], "both");
        dual.WorkAreas["left"] = new(-300, 0, 0, 200);
        var two = RestorePlan.Build(dual, [Icon("A", 2, 1), Icon("B", 2, 0), Icon("C", 1, 1)],
            [Icon("A", 4, 1), Icon("B", 2, 0), Icon("C", 1, 1), Icon("extra", 2, 1)], (100, 100));
        Check(two.Extras.Single() == Icon("extra", 1, 0), "prefer original monitor and exclude taskbar");
        var full = RestorePlan.Build(dual, [Icon("A", 2, 0)],
            [Icon("A", 3, 0), Icon("extra", 2, 0), Icon("1", 0, 0), Icon("2", 0, 1),
             Icon("3", 1, 0), Icon("4", 1, 1), Icon("5", 2, 1)], (100, 100));
        Check(full.Extras.Contains(Icon("extra", 3, 0)), "overflow to second monitor when first is full");

        var left = new DesktopIcon("工作台", 0, 10, 5, @"C:\Users\A\Desktop\工作台.lnk", @"C:\App.exe");
        var right = left with { X = 110, ParsingName = @"C:\Users\Public\Desktop\工作台.lnk" };
        var third = left with { ParsingName = @"C:\Users\A\Desktop\工作台.url" };
        var reordered = new MemoryDesktop { Items = [third, right with { X = 210 }, left with { X = 110 }] };
        var sameName = RestorePlan.Build(profile, [left, right], reordered.Items, (100, 100));
        var stages = sameName.Stages(reordered.Items);
        int reads = 0;
        var actual = sameName.Execute(reordered, reordered.ReadItems(), stages, () =>
        {
            reordered.Items.Reverse();
            reads++;
            return reordered.ReadItems();
        });
        Check(reads >= 2 && actual.Contains(left) && actual.Contains(right) && actual.Contains(sameName.Extras.Single()),
            "same names and link targets, distinct paths, changing enumeration order");
        var stuck = new MemoryDesktop { Items = [third, right with { X = 210 }, left with { X = 110 }] };
        var start = stuck.ReadItems();
        int refused = 0;
        sameName.Execute(stuck, start, stages, () =>
        {
            if (stuck.Items[1] != start[1] || stuck.Items[2] != start[2]) throw new Exception("premature move");
            stuck.Items = [.. start];
            refused++;
            return stuck.ReadItems();
        });
        Check(refused == 2, "unverified clearance stops original moves after one retry");
    }
    private static void CheckNewSlot(MainWindow window, LayoutStore store, string key)
    {
        // Exercise the real modal dialog with the test-only store and MemoryDesktop.
        new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        void Prompt(string expected, string? replacement, bool cancel)
        {
            bool selected = false, validated = false;
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<PanelDialog>().Single();
                selected = dialog.Input.Text == expected && dialog.Input.SelectedText == expected;
                if (cancel) Render((FrameworkElement)dialog.Content, 460, 260, "NewLayout");
                dialog.Input.Text = "  ";
                validated = !dialog.Accept.IsEnabled;
                dialog.Input.Text = replacement ?? expected;
                if (cancel) dialog.Close();
                else Click(dialog.Accept);
            }));
            Click(window.AddButton);
            Check(selected && validated, $"preselected {expected} and blank input blocked");
        }
        var before = window.Slots.SelectedIndex;
        Prompt("布局 4", null, true);
        Check(window.Slots.Items.Count == 3 && window.Slots.SelectedIndex == before, "cancel preserves slots and selection");
        Prompt("布局 4", "  阅读模式  ", false);
        Check(window.Slots.SelectedIndex == 3 && window.Selection.Text == "阅读模式" && !window.RestoreButton.IsEnabled,
            "create named empty slot and select it");
        Prompt("布局 5", null, false);
        Check(new LayoutStore(store.DirectoryPath).Get(key).Slots.Last().Name == "布局 5", "default name persisted");
        Prompt("布局 6", "空白布局", false);
        Click(window.SaveButton);
        Check(store.Get(key).Slots.Last().Name == "空白布局", "preserve explicit name on first save");
    }

    private static void CheckLegacy(MainWindow window, LayoutStore store, string key, MemoryDesktop desktop)
    {
        var before = desktop.ReadItems();
        var group = store.Get(key);
        var legacy = new Slot("旧布局", [new("C", 0, 10, 5), new("C", 1, 110, 5)], DateTime.Now);
        group.Slots.Add(legacy);
        group.Selected = group.Slots.Count - 1;
        window.RefreshDisplay(true);
        Check(window.RestoreLabel.Text == "另存当前桌面", "legacy warning instead of restore");
        foreach (bool save in new[] { false, true })
        {
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<PanelDialog>().Single();
                dialog.Input.Text = "测试新版";
                if (save) Click(dialog.Accept);
                else dialog.Close();
            }));
            Click(window.RestoreButton);
            Check(desktop.Items.SequenceEqual(before) && store.Get(key).Slots.Contains(legacy)
                && store.Get(key).Slots.Last().NeedsResave != save, $"legacy save={save} preserves desktop and old slot");
        }
        var snapshot = new LayoutStore(store.DirectoryPath).Get(key).Slots.Last();
        Check(snapshot.Name == "测试新版" && snapshot.Items!.Select(i => i.Identity).SequenceEqual(before.Select(i => i.Identity)),
            "saved fresh snapshot by stable identifier");
    }
    private static void Render(FrameworkElement root, int w, int h, string name)
    {
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts");
        using var file = File.Create($"artifacts/{name}.png");
        encoder.Save(file);
    }

    // Explicit opt-in. Never call Arrange or Restore on a real desktop.
    private static void CheckLiveSnapshot()
    {
        var profile = DisplayProfile.Current();
        var service = new IconLayoutService();
        var icons = service.ReadItems();
        Console.WriteLine($"Desktop icon count: {icons.Count}");
        Check(icons.Count > 0, "desktop is readable");
        Check(icons.Select(i => i.Identity).Distinct(StringComparer.OrdinalIgnoreCase).Count() == icons.Count,
            "unique icon identities");
        var outside = icons.Count(i => i.X < 0 || i.Y < 0 || i.X >= profile.Width || i.Y >= profile.Height);
        Console.WriteLine($"Outside bounds: {outside}, duplicate positions: {icons.Count - icons.Select(i => (i.X, i.Y)).Distinct().Count()}");
        Check(outside == 0, "coordinates meet restore preconditions");
        Check(profile.Key == DisplayProfile.Current().Key && icons.SequenceEqual(service.ReadItems()),
            "stable profile and positions across two reads");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopLayoutAssistant");
        var saved = new LayoutStore(folder).Get(profile.Key);
        var current = icons.ToDictionary(i => i.Identity, StringComparer.OrdinalIgnoreCase);
        void Compare(string label, Slot slot)
        {
            if (slot.Items == null) return;
            if (slot.NeedsResave) { Console.WriteLine($"{label}: legacy, resave required"); return; }
            int missing = 0, moved = 0;
            foreach (var point in slot.Items)
            {
                if (!current.TryGetValue(point.Identity, out var now)) missing++;
                else if (point.X != now.X || point.Y != now.Y) moved++;
            }
            Console.WriteLine($"{label}: same={slot.Items.Count - missing - moved}, moved={moved}, missing={missing}, added={icons.Count - slot.Items.Count + missing}");
        }
        for (int i = 0; i < saved.Slots.Count; i++) Compare($"Slot {i + 1}", saved.Slots[i]);
        foreach (var entry in saved.History) Compare($"{entry.Saved:HH:mm:ss} {entry.Name}", entry);
        var spacing = service.Spacing();
        foreach (var slot in saved.Slots.Where(s => s.Items != null && s.Saved != null && !s.NeedsResave))
        {
            foreach (var entry in saved.History.Where(h => h.Name == "恢复前" && h.Items != null && !h.NeedsResave))
            {
                var replay = new MemoryDesktop { Items = entry.Items!.ToList() };
                var restore = RestorePlan.Build(profile, slot.Items!, replay.Items, spacing);
                restore.Execute(replay, replay.ReadItems(), restore.Stages(replay.Items), replay.ReadItems);
                Check(DesktopGrid.Moved([.. restore.Originals, .. restore.Extras], replay.Items) == 0,
                    $"history simulation {entry.Saved:HH:mm:ss}: originals={restore.Originals.Count}, extras={restore.Extras.Count}, relocated={DesktopGrid.Moved(restore.Extras, entry.Items!)}");
            }
        }
        var plan = DesktopGrid.Plan(profile, icons, spacing, false);
        Console.WriteLine($"Read-only preview. Grid {spacing.Width} x {spacing.Height}, moves {DesktopGrid.Moved(icons, plan)}");
        Check(plan.Count == icons.Count && plan.DistinctBy(i => (i.X, i.Y)).Count() == icons.Count, "live arrangement plan without moving icons");
        var dir = Directory.CreateTempSubdirectory("DeskRecallSnapshot").FullName;
        try
        {
            var group = new LayoutGroup();
            var detailed = icons.ConvertAll(IconLayoutService.WithMetadata);
            Check(detailed.All(i => !string.IsNullOrWhiteSpace(i.ParsingName) && !string.IsNullOrWhiteSpace(i.Name)
                && i.Kind != null), "complete Shell identifiers and metadata");
            Console.WriteLine($"One-character names={icons.Count(i => i.Name.Length == 1)}, shortcuts={icons.Count(i => i.IsShortcut)}, targets={detailed.Count(i => i.ShortcutTarget != null)}");
            group.Slots[0] = new("Snapshot", detailed, DateTime.Now);
            new LayoutStore(dir).Save(profile.Key, group, true);
            var reloaded = new LayoutStore(dir).Get(profile.Key).Slots[0].Items;
            Check(reloaded != null && detailed.SequenceEqual(reloaded), "live snapshot round trip");
        }
        finally { Directory.Delete(dir, true); }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        CheckConflicts();
        if (args.Contains("--probe")) { DesktopProbe.Run(); return; }
        if (args.Contains("--snapshot")) CheckLiveSnapshot();
        if (args.Contains("--display"))
        {
            var actual = DisplayProfile.Current();

            foreach (var display in ScreenInfo.Read(actual))
                Console.WriteLine(display.Summary);
            Check(actual.Width > 0 && actual.Height > 0, "Windows display detection");
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopLayoutAssistant");
            var local = new LayoutStore(folder);
            Console.WriteLine("Legacy layouts readable: " + local.Legacy(actual).Count());
            Console.WriteLine("WPF profiles readable: " + local.Profiles.Count());
            Check(local.Profiles.All(p => local.Get(p.Key).Slots.Count > 0), "read WPF profile metadata");
        }
        var app = new Application();
        var folderName = Directory.CreateTempSubdirectory("DeskRecallTest").FullName;
        try
        {
            var store = new LayoutStore(folderName);
            var desktop = new MemoryDesktop();
            var external = new DisplayProfile("外接显示器", [new(@"\\.\DISPLAY2", 0, 0, 2560, 1440, true, 144)], "one");
            // Both were previously classified as external on a driver reporting -1.
            var first = new DisplayProfile("外接显示器", [new(@"\\.\DISPLAY1", 0, 0, 2560, 1600, true, 144)], "0/-1/0/1");
            var profile = external;
            List<ScreenInfo> Panels(DisplayProfile p) =>
            [
                new(first.Primary.DeviceName,"Panel A",2560,1600,120,p==first,p==first?"当前输出":"未输出 · 面板首选模式"),
                new(external.Primary.DeviceName,"Panel B",2560,1440,319.98,p==external,"当前输出")
            ];
            var window = new MainWindow(store, desktop, () => profile, false, Panels);
            Button Tab(int index) => (Button)((Border)window.Modes.Children[index]).Child;
            string Card(int index) => string.Join(" ", ((StackPanel)((ToolTip)Tab(index).ToolTip).Content)
                .Children.OfType<TextBlock>().Select(t => t.Text));
            Check(window.Modes.Children.Count == 4 && window.OutputName.Text.Contains("屏幕 2"), "active screen by DISPLAY number");
            var tip = Card(0);
            Check(new[] { "DISPLAY1", "Panel A", "2560 × 1600", "16:10", "120 Hz", "未输出" }.All(tip.Contains)
                && Card(1).Contains("DISPLAY2") && Card(1).Contains("16:9")
                && Card(2).Contains("Panel A") && Card(3).Contains("Panel B"), "screen and dual-mode info cards");
            Check(window.Slots.Items.Count == 3 && !window.RestoreButton.IsEnabled, "three empty slots");
            Click(window.SaveButton);
            Check(window.Map.Children.Count == 23 && window.RestoreButton.IsEnabled, "save and preview");
            var initial = desktop.ReadItems();
            desktop.Items[0] = initial[0] with { X = 852 };
            desktop.Items.Add(initial[0] with { Name = "New", ParsingName = "test:new" });
            desktop.Items.Add(new("Still", 0, 1116, 55, "test:still"));
            var withExtras = desktop.ReadItems();
            desktop.PushNeighbourOnce = true;
            Click(window.RestoreButton);
            Check(!desktop.PushNeighbourOnce && initial.All(i => desktop.Items.Contains(i)) && desktop.Items.Count == 25 &&
                  desktop.Items.Contains(withExtras[^1]) && desktop.Items.DistinctBy(i => (i.X, i.Y)).Count() == 25,
                  "restore corrects a pushed neighbour, prioritizes saved icons and keeps additions");
            Click(window.UndoButton);
            Check(desktop.Items.SequenceEqual(withExtras), "undo restores extra icons too");
            desktop.Items = initial;
            if (args.Contains("--render"))
            {
                foreach (var (w, h) in new[] { (720, 492), (1440, 900), (1600, 900) })
                {
                    window.ResizeSurface(new Size(w, h));
                    Render(window.Surface, w, h, $"Rosso-{w}");
                    Check(Math.Abs(window.Surface.ActualWidth * window.Zoom.ScaleX - w) < 2 &&
                          Math.Abs(window.Surface.ActualHeight * window.Zoom.ScaleY - h) < 2, $"responsive {w}x{h}");
                }
                var preferences = new PanelDialog("设置", "将鼠标移到两张样品卡上体验动效，点击选择，保存后应用。", "保存设置");
                preferences.Settings(store);
                Render((FrameworkElement)preferences.Content, 630, 636, "Preferences");
                var rename = new PanelDialog("重命名布局", "为这份桌面布局起一个容易辨认的名字。", "保存名称");
                rename.EditName("日常办公");
                Render((FrameworkElement)rename.Content, 460, 260, "Rename");
                rename.Input.Text = " ";
                Check(!rename.Accept.IsEnabled, "empty input blocked");
                rename.Input.Text = "我的布局";
                Check(rename.Accept.IsEnabled, "native WPF input accepted");
            }
            foreach (int tab in new[] { 0, 2, 3 })
            {
                Click(Tab(tab));
                Check(!window.SaveButton.IsEnabled && !window.RestoreButton.IsEnabled &&
                    !window.ArrangeButton.IsEnabled && !window.AddButton.IsEnabled &&
                    window.ModeLabel.Text.Contains(new[] { "屏幕 1", "", "双屏复制", "双屏扩展" }[tab]),
                    $"preview tab {tab}, no desktop mutations");
            }
            Click(Tab(1));
            window.RefreshDisplay(true);
            Check(window.RestoreButton.IsEnabled && window.Map.Children.Count == 23, "return to active tab");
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
            Click(window.SaveButton);
            Click(Tab(0));
            Check(!window.SaveButton.IsEnabled && window.OutputName.Text.Contains("双屏复制"), "single tab during clone");
            profile = first;
            Check(window.RefreshDisplay() && profile.Ratio == "16:10" && window.OutputName.Text.Contains("屏幕 1"),
                "unknown connector now shows screen 1");
            Click(Tab(1));
            Check(window.Map.Children.Count == 23 && !window.RestoreButton.IsEnabled && !window.UndoButton.IsEnabled,
                "preview inactive saved layout");
            window.Slots.SelectedIndex = 1;
            Check(store.Get(external.Key).Selected == 0 && !window.SaveButton.IsEnabled, "preview selection stays local");
            Click(Tab(0));
            Check(window.SaveButton.IsEnabled && !window.RestoreButton.IsEnabled, "active first screen empty");
            profile = external with { Screens = [external.Primary with { Dpi = 96 }] };
            Check(window.RefreshDisplay() && !window.RestoreButton.IsEnabled, "DPI isolation");
            profile = new("双屏扩展", [new("left", -1920, 0, 1920, 1080, false, 96), external.Primary], "both");
            Check(window.RefreshDisplay() && profile.Width == 4480 && !window.UndoButton.IsEnabled, "extended desktop");
            Click(window.SaveButton);
            Click(Tab(2));
            Check(!window.SaveButton.IsEnabled && window.Map.Children.Count == 23, "clone preview during extend");
            profile = external;
            Check(window.RefreshDisplay() && window.RestoreButton.IsEnabled && desktop.Items[0].X == 320, "no automatic movement");
            Click(Tab(3));
            Check(window.Map.Children.Count == 25 && !window.RestoreButton.IsEnabled, "extended preview includes both monitors");
            Click(Tab(1));
            var before = desktop.ReadItems();
            var plan = DesktopGrid.Plan(profile, before, desktop.Spacing(), false);
            Check(DesktopGrid.Moved(before, plan) > 0 && DesktopGrid.Moved(plan, DesktopGrid.Plan(profile, plan, desktop.Spacing(), false)) == 0, "compact arrangement is idempotent");
            window.ApplyArrangement(before, plan);
            Check(DesktopGrid.Moved(desktop.Items, plan) == 0, "arrangement applied to simulation");
            Click(window.UndoButton);
            Check(desktop.Items.SequenceEqual(before), "undo simulated arrangement");
            store.Preferences(true, true, false);
            var preferencesAfterRestart = new LayoutStore(folderName);
            Check(preferencesAfterRestart.Pulse && preferencesAfterRestart.CloseToTray && !preferencesAfterRestart.Ask, "saved preferences");
            for (int i = 0; i < 11; i++)
            {
                desktop.Items[0] = initial[0] with { X = 320 };
                Click(window.RestoreButton);
            }
            var lastHistory = store.Get(profile.Key).History[0];
            Click(window.RestoreButton);
            Check(store.Get(profile.Key).History[0] == lastHistory, "no-op restore preserves undo");
            var reloaded = new LayoutStore(folderName).Get(profile.Key);
            Check(reloaded.Slots[0].Items?.Count == 23 && reloaded.History.Count == 10, "persistence and history cap");
            Check(new LayoutGroup { Slots = [new("布局 2")] }.NextName() == "布局 3", "skip occupied default after deletion");
            if (args.Contains("--dialogs"))
            {
                CheckNewSlot(window, store, profile.Key);
                CheckLegacy(window, store, profile.Key, desktop);
            }
            window.Close();
        }
        finally { Directory.Delete(folderName, true); }
    }
}
