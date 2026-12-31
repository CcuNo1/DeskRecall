using System.IO;
using DesktopLayoutAssistant;

// Opt-in Windows integration check. The only allowed moves are two disposable
// test files. Cleanup is restricted to files created by this invocation.
internal sealed class DesktopProbe : IDesktop
{
    private readonly IconLayoutService desktop = new();
    private readonly string folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private readonly string prefix = "DeskRecall测试-" + Guid.NewGuid().ToString("N");
    private string First => Path.Combine(folder, prefix + "-原快捷方式.lnk");
    private string Second => Path.Combine(folder, prefix + "-新增.txt");
    private readonly List<DesktopIcon> baseline;

    private DesktopProbe() => baseline = desktop.ReadItems();

    public static void Run()
    {
        using var view = new DesktopView();
        if (view.AutoArrange) throw new InvalidOperationException("Auto arrange is enabled.");
        var test = new DesktopProbe();
        try { test.CheckConflict(); }
        finally
        {
            test.WaitFor(0);
            Console.WriteLine($"PASS cleaned test files, all {test.baseline.Count} original icons unchanged");
        }
    }

    public List<DesktopIcon> ReadItems()
    {
        var items = desktop.ReadItems();
        var original = items.Where(i => i.Identity != First && i.Identity != Second).ToList();
        if (original.Count != baseline.Count || !original.ToHashSet().SetEquals(baseline))
            throw new InvalidOperationException("Desktop changed independently. Stopping probe.");
        return items;
    }

    public void MoveItems(List<DesktopIcon> before, List<DesktopIcon> moves)
    {
        if (moves.Any(i => i.Identity != First && i.Identity != Second))
            throw new InvalidOperationException("Refusing to move a non-test item.");
        desktop.MoveItems(before, moves);
        Thread.Sleep(250);
    }

    public (int Width, int Height) Spacing() => desktop.Spacing();

    private List<DesktopIcon> WaitFor(int added)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            Thread.Sleep(200);
            var items = ReadItems();
            if (items.Count == baseline.Count + added) return items;
        }
        throw new InvalidOperationException("Timed out waiting for Explorer to update.");
    }

    private sealed class Temporary : IDisposable
    {
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
        private static extern void SHChangeNotify(int change, uint flags, string path, nint unused);
        private readonly string path;
        public Temporary(string path, byte[] bytes)
        {
            this.path = path;
            using var file = new FileStream(path, FileMode.CreateNew);
            try { file.Write(bytes); }
            catch { file.Dispose(); Dispose(); throw; }
            file.Dispose();
            SHChangeNotify(2, 0x1005, path, 0);
        }
        public void Dispose()
        {
            File.Delete(path);
            SHChangeNotify(4, 0x1005, path, 0);
        }
    }

    private void CheckConflict()
    {
        var profile = DisplayProfile.Current();
        var spacing = Spacing();
        var shortcut = File.ReadAllBytes(Path.Combine(folder, "DeskRecall.lnk"));
        using var first = new Temporary(First, shortcut);
        var saved = WaitFor(1);
        var icon = saved.Single(i => i.Identity == First);
        if (icon.Name.Length < 10) throw new Exception("Truncated shortcut name");
        using var second = new Temporary(Second, []);
        var both = WaitFor(2);
        var extra = both.Single(i => i.Identity == Second);
        // Vacate the shortcut's position, then put the new file there.
        var candidates = DesktopGrid.Plan(profile, both, spacing, false);
        var screen = profile.Primary;
        var area = profile.WorkAreas[screen.DeviceName];
        var sample = candidates.First(i => i.X >= screen.X - profile.Left && i.X < screen.X - profile.Left + screen.Width);
        int x0 = area.Left - profile.Left, y0 = area.Top - profile.Top;
        var spare = (from x in Enumerable.Range(0, (area.Right - area.Left) / spacing.Width)
                     from y in Enumerable.Range(0, (area.Bottom - area.Top) / spacing.Height)
                     let px = x0 + (sample.X - x0) % spacing.Width + x * spacing.Width
                     let py = y0 + (sample.Y - y0) % spacing.Height + y * spacing.Height
                     where both.All(i => Math.Abs(i.X - px) >= spacing.Width || Math.Abs(i.Y - py) >= spacing.Height)
                     select icon with { X = px, Y = py }).First();
        MoveItems(both, [spare]);
        var vacated = ReadItems();
        if (!vacated.Contains(spare)) throw new Exception("Shell did not accept test movement");
        MoveItems(vacated, [extra with { X = icon.X, Y = icon.Y }]);
        var conflict = ReadItems();
        if (!conflict.Contains(extra with { X = icon.X, Y = icon.Y })) throw new Exception("Conflict setup failed");
        var plan = RestorePlan.Build(profile, saved, conflict, spacing);
        plan.Execute(this, conflict, plan.Stages(conflict), ReadItems);
        Thread.Sleep(650);
        var after = ReadItems();
        if (!after.Contains(icon) || !after.Contains(plan.Extras.Single()) || plan.Extras.Single().X == icon.X && plan.Extras.Single().Y == icon.Y)
            throw new Exception("Conflict did not resolve.");
        Console.WriteLine("PASS real Explorer shortcut restored and conflicting file relocated");
    }
}
