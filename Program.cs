using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopLayoutAssistant;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, "Local\\DesktopLayoutAssistant", out var isFirstInstance);
        if (!isFirstInstance) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayContext());
        instance.ReleaseMutex();
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem automaticItem;
    private readonly ToolStripMenuItem undoItem;
    private readonly LayoutStore store = new();
    private readonly IconLayoutService icons = new();
    private readonly DisplayMessageWindow displayWindow;
    private readonly MainWindow mainWindow;
    private string activeProfile = DisplayProfile.CurrentKey();
    private bool automatic = true;
    private bool switching;
    private List<DesktopIcon>? undoLayout;

    public TrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开布局界面", null, (_, _) => mainWindow!.ShowFromTray());
        menu.Items.Add("恢复当前所选布局", null, (_, _) => mainWindow!.RestoreCurrentSelection());
        menu.Items.Add("立即自动排版", null, (_, _) => Arrange());
        undoItem = new ToolStripMenuItem("撤回上一步", null, (_, _) => Undo()) { Enabled = false };
        menu.Items.Add(undoItem);
        menu.Items.Add(new ToolStripSeparator());
        automaticItem = new ToolStripMenuItem("自动切换布局", null, (sender, _) =>
        {
            automatic = !automatic;
            if (sender is ToolStripMenuItem item) item.Checked = automatic;
        }) { Checked = true, CheckOnClick = false };
        menu.Items.Add(automaticItem);
        menu.Items.Add("打开布局数据文件夹", null, (_, _) =>
            Process.Start(new ProcessStartInfo("explorer.exe", store.DirectoryPath) { UseShellExecute = true }));
        menu.Items.Add("退出", null, (_, _) => ExitThread());

        tray = new NotifyIcon
        {
            Text = "桌面布局助手",
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => mainWindow!.ShowFromTray();
        displayWindow = new DisplayMessageWindow(OnDisplayChanged);
        mainWindow = new MainWindow(
            SaveLayout,
            RestoreLayout,
            Arrange,
            Undo,
            value =>
            {
                automatic = value;
                automaticItem!.Checked = value;
            },
            () => automatic,
            store.HasSlot,
            DisplayRatio.Current,
            ExitThread);
        mainWindow.Show();
    }

    private void SaveLayout(string ratio, int slot)
    {
        try
        {
            var items = icons.ReadItems();
            store.SaveSlot(ratio, slot, items);
            tray.ShowBalloonTip(1800, "布局已保存", $"已保存 {ratio} 样式 {slot}，共 {items.Count} 个图标。", ToolTipIcon.Info);
            mainWindow.RefreshSlots();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void RestoreLayout(string ratio, int slot)
    {
        try
        {
            var saved = store.LoadSlot(ratio, slot);
            if (saved is null)
            {
                MessageBox.Show($"{ratio} 的样式 {slot} 还没有保存布局。", "空白样式", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            CaptureUndo();
            var result = icons.Restore(saved);
            tray.ShowBalloonTip(2200, "布局已恢复", $"恢复 {result.Restored} 个，跳过 {result.Missing} 个已不存在的图标；新增图标保持原位。", ToolTipIcon.Info);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Arrange()
    {
        try
        {
            CaptureUndo();
            icons.Arrange();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void CaptureUndo()
    {
        undoLayout = icons.ReadItems();
        undoItem.Enabled = undoLayout.Count > 0;
        mainWindow.SetCanUndo(undoItem.Enabled);
    }

    private void Undo()
    {
        if (undoLayout is null) return;
        try
        {
            icons.Restore(undoLayout);
            undoLayout = null;
            undoItem.Enabled = false;
            mainWindow.SetCanUndo(false);
            tray.ShowBalloonTip(1800, "已撤回", "已恢复到上一步布局操作之前。", ToolTipIcon.Info);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OnDisplayChanged()
    {
        if (switching) return;
        switching = true;
        try
        {
            var next = DisplayProfile.CurrentKey();
            if (next == activeProfile) return;
            activeProfile = next;
            undoLayout = null;
            undoItem.Enabled = false;
            mainWindow.SetCanUndo(false);
            mainWindow.RefreshProfile();
            if (automatic) mainWindow.RestoreCurrentSelection();
        }
        finally { switching = false; }
    }

    private static void ShowError(Exception ex) =>
        MessageBox.Show(ex.Message, "桌面布局助手", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    protected override void ExitThreadCore()
    {
        displayWindow.Dispose();
        mainWindow.CloseForExit();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}

internal sealed class MainWindow : Form
{
    private static readonly string[] Ratios = ["16:9", "16:10", "4:3", "3:2", "21:9", "32:9", "4:4"];
    private readonly Action<string, int> saveLayout;
    private readonly Action<string, int> restoreLayout;
    private readonly Action arrange;
    private readonly Action undo;
    private readonly Action<bool> setAutomatic;
    private readonly Func<bool> getAutomatic;
    private readonly Func<string, int, bool> hasSlot;
    private readonly Func<string> getCurrentRatio;
    private readonly Action exitApplication;
    private readonly ComboBox ratioSelector;
    private readonly LayoutCard[] slotCards = new LayoutCard[3];
    private readonly Label currentRatioLabel;
    private readonly Label selectionLabel;
    private readonly CheckBox automaticToggle;
    private readonly RoundedButton undoButton;
    private string selectedRatio;
    private int selectedSlot = 1;
    private bool allowClose;

    public MainWindow(Action<string, int> saveLayout, Action<string, int> restoreLayout,
        Action arrange, Action undo, Action<bool> setAutomatic, Func<bool> getAutomatic,
        Func<string, int, bool> hasSlot, Func<string> getCurrentRatio, Action exitApplication)
    {
        this.saveLayout = saveLayout;
        this.restoreLayout = restoreLayout;
        this.arrange = arrange;
        this.undo = undo;
        this.setAutomatic = setAutomatic;
        this.getAutomatic = getAutomatic;
        this.hasSlot = hasSlot;
        this.getCurrentRatio = getCurrentRatio;
        this.exitApplication = exitApplication;
        selectedRatio = getCurrentRatio();

        Text = "GRIDSHIFT · 桌面布局助手";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(1164, 736);
        BackColor = Color.FromArgb(8, 11, 24);
        ForeColor = Color.FromArgb(238, 241, 255);
        Font = new Font("Microsoft YaHei UI", 9F);

        var header = new Panel { Dock = DockStyle.Top, Height = 108, BackColor = Color.FromArgb(21, 27, 52) };
        var title = new Label
        {
            Text = "GRIDSHIFT",
            Font = new Font("Microsoft YaHei UI", 22F, FontStyle.Bold),
            ForeColor = Color.FromArgb(247, 248, 255),
            AutoSize = true,
            Location = new Point(88, 22)
        };
        var subtitle = new Label
        {
            Text = "DESKTOP LAYOUT CONTROL  ·  为不同屏幕比例保存独立布局",
            Font = new Font("Microsoft YaHei UI", 10F),
            ForeColor = Color.FromArgb(166, 174, 201),
            AutoSize = true,
            Location = new Point(89, 61)
        };
        header.Controls.AddRange([title, subtitle]);
        Controls.Add(header);

        var ratioTitle = new Label { Text = "布局比例", AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(238, 241, 255), Location = new Point(52, 142) };
        currentRatioLabel = new Label { AutoSize = true, ForeColor = Color.FromArgb(101, 231, 255), Location = new Point(52, 169) };
        ratioSelector = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(880, 143),
            Size = new Size(250, 34),
            BackColor = Color.FromArgb(32, 39, 68),
            ForeColor = Color.FromArgb(238, 241, 255),
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        ratioSelector.Items.AddRange(Ratios);
        ratioSelector.SelectedItem = selectedRatio;
        ratioSelector.SelectedIndexChanged += (_, _) =>
        {
            if (ratioSelector.SelectedItem is string ratio)
            {
                selectedRatio = ratio;
                RefreshSlots();
            }
        };
        var chooseRatioLabel = new Label { Text = "选择要管理的屏幕比例", AutoSize = true, ForeColor = Color.FromArgb(119, 128, 158), Location = new Point(880, 124) };
        Controls.AddRange([ratioTitle, currentRatioLabel, chooseRatioLabel, ratioSelector]);

        var cardTitle = new Label { Text = "布局工作区", AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(238, 241, 255), Location = new Point(52, 220) };
        var cardHint = new Label { Text = "选择屏幕比例与样式槽位。每次恢复前都会自动保留撤回点。", AutoSize = true, ForeColor = Color.FromArgb(166, 174, 201), Location = new Point(52, 247) };
        Controls.AddRange([cardTitle, cardHint]);

        for (var i = 0; i < slotCards.Length; i++)
        {
            var slot = i + 1;
            var card = new LayoutCard(slot, new Point(52 + i * 360, 282));
            card.Clicked += (_, _) =>
            {
                selectedSlot = slot;
                RefreshSlots();
            };
            slotCards[i] = card;
            Controls.Add(card);
        }

        selectionLabel = new Label { AutoSize = true, ForeColor = Color.FromArgb(166, 174, 201), Location = new Point(52, 530) };
        var saveButton = CreateActionButton("保存当前排列", new Point(52, 575), Color.FromArgb(95, 125, 221));
        var restoreButton = CreateActionButton("恢复布局", new Point(240, 575), Color.FromArgb(35, 67, 112));
        var arrangeButton = CreateActionButton("自动排版", new Point(428, 575), Color.FromArgb(32, 41, 67));
        undoButton = CreateActionButton("撤回上一步", new Point(616, 575), Color.FromArgb(68, 42, 82));
        undoButton.Enabled = false;
        automaticToggle = new CheckBox
        {
            Text = "切换显示器时自动恢复当前比例下所选样式",
            AutoSize = true,
            ForeColor = Color.FromArgb(166, 174, 201),
            Location = new Point(800, 588),
            Checked = getAutomatic()
        };
        automaticToggle.CheckedChanged += (_, _) => setAutomatic(automaticToggle.Checked);
        saveButton.Click += (_, _) =>
        {
            if (!ConfirmRatioMatch()) return;
            saveLayout(selectedRatio, selectedSlot);
            RefreshSlots();
        };
        restoreButton.Click += (_, _) => RestoreCurrentSelection();
        arrangeButton.Click += (_, _) => arrange();
        undoButton.Click += (_, _) => undo();
        Controls.AddRange([selectionLabel, saveButton, restoreButton, arrangeButton, undoButton, automaticToggle]);
        RefreshProfile();
        FormClosing += (_, _) =>
        {
            if (allowClose) return;
            allowClose = true;
            exitApplication();
        };
    }

    private static RoundedButton CreateActionButton(string text, Point location, Color color) => new(text, location, color);

    public void CloseForExit()
    {
        allowClose = true;
        Close();
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        RefreshProfile();
    }

    public void RefreshProfile()
    {
        var current = getCurrentRatio();
        currentRatioLabel.Text = $"当前主显示器比例：{current}";
        if (ratioSelector.Items.Contains(current)) ratioSelector.SelectedItem = current;
        RefreshSlots();
    }

    public void RefreshSlots()
    {
        for (var i = 0; i < slotCards.Length; i++)
        {
            var slot = i + 1;
            slotCards[i].UpdateState(hasSlot(selectedRatio, slot), selectedSlot == slot);
        }
        selectionLabel.Text = $"当前选择：{selectedRatio} · 排列样式 {selectedSlot} · {(hasSlot(selectedRatio, selectedSlot) ? "已有布局" : "空白，可保存当前桌面")}";
    }

    public void RestoreCurrentSelection()
    {
        if (!ConfirmRatioMatch()) return;
        restoreLayout(selectedRatio, selectedSlot);
    }

    public void SetCanUndo(bool enabled) => undoButton.Enabled = enabled;

    private bool ConfirmRatioMatch()
    {
        var current = getCurrentRatio();
        if (string.Equals(current, selectedRatio, StringComparison.Ordinal)) return true;
        MessageBox.Show($"屏幕比例不统一。当前屏幕是 {current}，所选布局是 {selectedRatio}。请切换到匹配比例后再保存或恢复。",
            "屏幕比例不匹配", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }
}

internal sealed class RoundedButton : Control
{
    private readonly Color baseColor;
    private bool hovering;
    private bool pressed;
    private int glow;
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 16 };

    public RoundedButton(string text, Point location, Color color)
    {
        Text = text;
        Location = location;
        Size = new Size(140, 42);
        baseColor = color;
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        animation.Tick += (_, _) =>
        {
            var target = hovering ? 18 : 0;
            if (glow == target) { animation.Stop(); return; }
            glow += glow < target ? 3 : -3;
            Invalidate();
        };
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        hovering = true;
        animation.Start();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hovering = false;
        animation.Start();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(1, 1, Width - 3, Height - 3);
        using var path = RoundedPath(rect, 12);
        var color = pressed ? ControlPaint.Dark(baseColor, .15f) : ControlPaint.Light(baseColor, glow / 100f);
        using var brush = new SolidBrush(color);
        using var pen = new Pen(Color.FromArgb(100 + Math.Min(100, glow * 4), 132, 180, 255), 1.2F);
        e.Graphics.FillPath(brush, path);
        e.Graphics.DrawPath(pen, path);
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath RoundedPath(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class LayoutCard : Panel
{
    private readonly Label title;
    private readonly Label state;
    private readonly Panel preview;
    public event EventHandler? Clicked;

    public LayoutCard(int slot, Point location)
    {
        Location = location;
        Size = new Size(330, 230);
        BackColor = Color.FromArgb(21, 27, 50);
        BorderStyle = BorderStyle.FixedSingle;
        Cursor = Cursors.Hand;

        title = new Label
        {
            Text = $"样式 {slot:00}",
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(238, 241, 255),
            Location = new Point(20, 18),
            Cursor = Cursors.Hand
        };
        state = new Label
        {
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 9F),
            ForeColor = Color.FromArgb(119, 128, 158),
            Location = new Point(20, 52),
            Cursor = Cursors.Hand
        };
        preview = new Panel
        {
            Location = new Point(20, 82),
            Size = new Size(288, 112),
            BackColor = Color.FromArgb(9, 14, 31),
            BorderStyle = BorderStyle.FixedSingle,
            Cursor = Cursors.Hand
        };
        preview.Paint += PaintPreview;
        Controls.AddRange([title, state, preview]);
        Click += RaiseClicked;
        title.Click += RaiseClicked;
        state.Click += RaiseClicked;
        preview.Click += RaiseClicked;
    }

    public void UpdateState(bool saved, bool selected)
    {
        BackColor = selected ? Color.FromArgb(28, 43, 79) : Color.FromArgb(21, 27, 50);
        title.ForeColor = selected ? Color.FromArgb(141, 234, 255) : Color.FromArgb(238, 241, 255);
        state.Text = saved ? "● 已保存布局" : "○ 空白槽位 · 点击保存当前桌面";
        state.ForeColor = saved ? Color.FromArgb(95, 226, 206) : Color.FromArgb(119, 128, 158);
        preview.Invalidate();
        Invalidate();
    }

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        using var gridPen = new Pen(Color.FromArgb(28, 40, 71));
        for (var x = 24; x < preview.Width; x += 48) e.Graphics.DrawLine(gridPen, x, 0, x, preview.Height);
        for (var y = 20; y < preview.Height; y += 32) e.Graphics.DrawLine(gridPen, 0, y, preview.Width, y);
        using var iconBrush = new SolidBrush(Color.FromArgb(68, 106, 178));
        foreach (var point in new[] { new Point(16, 13), new Point(64, 13), new Point(112, 13), new Point(16, 45), new Point(64, 45) })
            e.Graphics.FillRectangle(iconBrush, point.X, point.Y, 25, 20);
        using var glowPen = new Pen(Color.FromArgb(94, 213, 255), 2);
        e.Graphics.DrawRectangle(glowPen, preview.Width - 88, 18, 58, 67);
    }

    private void RaiseClicked(object? sender, EventArgs e) => Clicked?.Invoke(this, e);
}

internal static class DisplayRatio
{
    private static readonly (string Name, double Value)[] KnownRatios =
    [
        ("16:9", 16d / 9), ("16:10", 16d / 10), ("4:3", 4d / 3), ("3:2", 3d / 2),
        ("21:9", 21d / 9), ("32:9", 32d / 9), ("4:4", 1d)
    ];

    public static string Current()
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? Screen.FromPoint(Cursor.Position).Bounds;
        var value = (double)bounds.Width / Math.Max(1, bounds.Height);
        var closest = KnownRatios.OrderBy(ratio => Math.Abs(ratio.Value - value)).First();
        return Math.Abs(closest.Value - value) <= 0.035 ? closest.Name : $"{bounds.Width}:{bounds.Height}";
    }
}

internal sealed class DisplayMessageWindow : NativeWindow, IDisposable
{
    private const int WmDisplayChange = 0x007E;
    private const int WmDeviceChange = 0x0219;
    private readonly Action changed;
    private readonly System.Windows.Forms.Timer debounce;

    public DisplayMessageWindow(Action changed)
    {
        this.changed = changed;
        CreateHandle(new CreateParams { Caption = "DesktopLayoutAssistant.DisplayWatcher" });
        debounce = new System.Windows.Forms.Timer { Interval = 900 };
        debounce.Tick += (_, _) => { debounce.Stop(); this.changed(); };
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is WmDisplayChange or WmDeviceChange)
        {
            debounce.Stop();
            debounce.Start();
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        debounce.Dispose();
        DestroyHandle();
    }
}

internal static class DisplayProfile
{
    public static string CurrentKey()
    {
        var screens = Screen.AllScreens
            .OrderBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(s => new { s.DeviceName, s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, s.Primary });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(screens))));
    }
}

internal sealed class LayoutStore
{
    private readonly string filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopLayoutAssistant", "layouts.json");
    public string DirectoryPath => Path.GetDirectoryName(filePath)!;

    public List<DesktopIcon>? Load(string profile)
    {
        if (!File.Exists(filePath)) return null;
        var data = JsonSerializer.Deserialize<Dictionary<string, List<DesktopIcon>>>(File.ReadAllText(filePath));
        return data is not null && data.TryGetValue(profile, out var items) ? items : null;
    }

    public List<DesktopIcon>? LoadSlot(string ratio, int slot) => Load(SlotKey(ratio, slot));

    public bool HasSlot(string ratio, int slot) => LoadSlot(ratio, slot) is not null;

    public void SaveSlot(string ratio, int slot, List<DesktopIcon> items) => Save(SlotKey(ratio, slot), items);

    private static string SlotKey(string ratio, int slot) => $"ratio:{ratio}:slot:{slot}";

    public void Save(string profile, List<DesktopIcon> items)
    {
        Directory.CreateDirectory(DirectoryPath);
        var data = File.Exists(filePath)
            ? JsonSerializer.Deserialize<Dictionary<string, List<DesktopIcon>>>(File.ReadAllText(filePath)) ?? new()
            : new Dictionary<string, List<DesktopIcon>>();
        data[profile] = items;
        var temp = filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, filePath, true);
    }
}

internal sealed record DesktopIcon(string Name, int DuplicateIndex, int X, int Y)
{
    [JsonIgnore]
    public string Identity => $"{Name}\0{DuplicateIndex}";
}

internal sealed record RestoreResult(int Restored, int Missing);

internal sealed class IconLayoutService
{
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessVmWrite = 0x0020;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;
    private const int LvmFirst = 0x1000;
    private const int LvmGetItemCount = LvmFirst + 4;
    private const int LvmGetItemPosition = LvmFirst + 16;
    private const int LvmSetItemPosition32 = LvmFirst + 49;
    private const int LvmGetItemTextW = LvmFirst + 115;
    private const int LvifText = 0x0001;

    public List<DesktopIcon> ReadItems()
    {
        var view = FindDesktopView();
        var process = OpenListViewProcess(view);
        try
        {
            var count = (int)SendMessage(view, LvmGetItemCount, IntPtr.Zero, IntPtr.Zero);
            var buffer = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)4096, MemCommit | MemReserve, PageReadWrite);
            if (buffer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var output = new List<DesktopIcon>(count);
                var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < count; i++)
                {
                    var name = ReadName(view, process, buffer, i);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var occurrence = nameCounts.GetValueOrDefault(name);
                    nameCounts[name] = occurrence + 1;
                    SendMessage(view, LvmGetItemPosition, (IntPtr)i, buffer);
                    if (!ReadProcessMemory(process, buffer, out NativePoint point, Marshal.SizeOf<NativePoint>(), out _))
                        continue;
                    output.Add(new DesktopIcon(name, occurrence, point.X, point.Y));
                }
                return output;
            }
            finally { VirtualFreeEx(process, buffer, UIntPtr.Zero, MemRelease); }
        }
        finally { CloseHandle(process); }
    }

    public RestoreResult Restore(List<DesktopIcon> saved)
    {
        var current = ReadItems();
        var currentByIdentity = current.ToDictionary(item => item.Identity, StringComparer.OrdinalIgnoreCase);
        var restored = 0;
        foreach (var item in saved)
        {
            if (!currentByIdentity.TryGetValue(item.Identity, out var present)) continue;
            SetPosition(present, item.X, item.Y);
            restored++;
        }
        return new RestoreResult(restored, Math.Max(0, saved.Count - restored));
    }

    public void Arrange()
    {
        var view = FindDesktopView();
        SendMessage(view, LvmFirst + 22, (IntPtr)0, IntPtr.Zero);
    }

    private void SetPosition(DesktopIcon item, int x, int y)
    {
        var current = ReadItems();
        var index = current.FindIndex(candidate => candidate.Identity.Equals(item.Identity, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        var view = FindDesktopView();
        var process = OpenListViewProcess(view);
        var remotePoint = VirtualAllocEx(process, IntPtr.Zero, (UIntPtr)Marshal.SizeOf<NativePoint>(), MemCommit | MemReserve, PageReadWrite);
        if (remotePoint == IntPtr.Zero)
        {
            CloseHandle(process);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        try
        {
            var point = new NativePoint { X = x, Y = y };
            if (!WriteProcessMemory(process, remotePoint, ref point, Marshal.SizeOf<NativePoint>(), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            SendMessage(view, LvmSetItemPosition32, (IntPtr)index, remotePoint);
        }
        finally
        {
            VirtualFreeEx(process, remotePoint, UIntPtr.Zero, MemRelease);
            CloseHandle(process);
        }
    }

    private static string ReadName(IntPtr view, IntPtr process, IntPtr remoteBuffer, int index)
    {
        var textBuffer = IntPtr.Add(remoteBuffer, 2048);
        var item = new NativeListViewItem { Mask = LvifText, Item = index, Text = textBuffer, TextMax = 256 };
        var itemAddress = remoteBuffer;
        if (!WriteProcessMemory(process, itemAddress, ref item, Marshal.SizeOf<NativeListViewItem>(), out _)) return string.Empty;
        SendMessage(view, LvmGetItemTextW, (IntPtr)index, itemAddress);
        var chars = new char[256];
        if (!ReadProcessMemory(process, textBuffer, chars, chars.Length * sizeof(char), out _)) return string.Empty;
        var end = Array.IndexOf(chars, '\0');
        return new string(chars, 0, end < 0 ? chars.Length : end);
    }

    private static IntPtr FindDesktopView()
    {
        var progman = FindWindow("Progman", null);
        var view = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view == IntPtr.Zero)
        {
            EnumWindows((top, _) =>
            {
                var candidate = FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (candidate == IntPtr.Zero) return true;
                view = candidate;
                return false;
            }, IntPtr.Zero);
        }
        var list = FindWindowEx(view, IntPtr.Zero, "SysListView32", "FolderView");
        if (list == IntPtr.Zero) throw new InvalidOperationException("找不到桌面图标列表。请确认 Windows 桌面已加载后重试。");
        return list;
    }

    private static IntPtr OpenListViewProcess(IntPtr view)
    {
        GetWindowThreadProcessId(view, out var processId);
        var handle = OpenProcess(ProcessVmOperation | ProcessVmRead | ProcessVmWrite | ProcessQueryInformation, false, processId);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法访问 Explorer 桌面图标列表。");
        return handle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeListViewItem
    {
        public uint Mask;
        public int Item;
        public int SubItem;
        public uint State;
        public uint StateMask;
        public IntPtr Text;
        public int TextMax;
        public int Image;
        public IntPtr Param;
        public int Indent;
        public int GroupId;
        public uint Columns;
        public IntPtr ColumnData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string? windowName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint allocationType, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint freeType);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, out NativePoint buffer, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, [Out] char[] buffer, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, ref NativeListViewItem buffer, int size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr process, IntPtr address, ref NativePoint buffer, int size, out IntPtr written);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
