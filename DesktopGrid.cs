namespace DesktopLayoutAssistant;

internal record WorkArea(int Left, int Top, int Right, int Bottom);

internal static class DesktopGrid
{
    // Pack each display separately, keeping the taskbar clear.
    public static List<DesktopIcon> Plan(DisplayProfile profile, List<DesktopIcon> items,
        (int Width, int Height) spacing, bool alphabetical)
    {
        var (dx, dy) = spacing;
        if (dx < 16 || dy < 16) throw new InvalidOperationException("系统未提供有效图标间距，已取消整理。");
        var result = new List<DesktopIcon>();
        foreach (var screen in profile.Screens)
        {
            int left = screen.X - profile.Left, top = screen.Y - profile.Top;
            var local = items.Where(i => i.X >= left && i.X < left + screen.Width && i.Y >= top && i.Y < top + screen.Height).ToList();
            if (local.Count == 0) continue;
            var work = profile.WorkAreas.GetValueOrDefault(screen.DeviceName) ??
                new WorkArea(screen.X, screen.Y, screen.X + screen.Width, screen.Y + screen.Height);
            int x = work.Left - profile.Left, y = work.Top - profile.Top;
            int cols = (work.Right - work.Left) / dx, rows = (work.Bottom - work.Top) / dy;
            if (rows * cols < local.Count)
                throw new InvalidOperationException("当前屏幕网格放不下所有图标，已保留原布局。可先减小桌面图标尺寸。");
            x += Offset(local.Select(item => item.X - x), dx);
            y += Offset(local.Select(item => item.Y - y), dy);
            var ordered = alphabetical ? local.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                : local.OrderBy(i => i.X).ThenBy(i => i.Y);
            int index = 0;
            foreach (var item in ordered)
            {
                result.Add(item with { X = x + index / rows * dx, Y = y + index % rows * dy });
                index++;
            }
        }
        if (result.Count != items.Count) throw new InvalidOperationException("部分图标位于屏幕范围外，请检查显示器设置。");
        return result;
    }

    internal static int Offset(IEnumerable<int> values, int step) =>
        values.GroupBy(n => ((n % step) + step) % step).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;

    public static int Moved(List<DesktopIcon> from, List<DesktopIcon> to)
    {
        var original = from.ToDictionary(i => i.Identity, StringComparer.OrdinalIgnoreCase);
        return to.Count(i => original.TryGetValue(i.Identity, out var old) && (old.X != i.X || old.Y != i.Y));
    }
}
