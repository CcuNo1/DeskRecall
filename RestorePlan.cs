namespace DesktopLayoutAssistant;

// Targets are final positions. Moves may also contain a temporary parking move
// when two or more icons are occupying each other's targets.
internal sealed record RestorePlan(List<DesktopIcon> Originals, List<DesktopIcon> Extras,
    List<DesktopIcon> Moves, int Missing)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly record struct Cell(int X, int Y);
    private static Cell At(DesktopIcon icon) => new(icon.X, icon.Y);

    public static RestorePlan Build(DisplayProfile profile, List<DesktopIcon> saved,
        List<DesktopIcon> current, (int Width, int Height) spacing)
    {
        var (dx, dy) = spacing;
        if (dx < 16 || dy < 16) throw new InvalidOperationException("无法读取桌面图标间距，未移动图标。");
        var positions = current.ToDictionary(i => i.Identity, At, Names);
        var known = saved.Select(i => i.Identity).ToHashSet(Names);
        var originals = saved.Where(i => positions.ContainsKey(i.Identity)).ToList();
        var reserved = originals.Select(At).ToHashSet();
        var gaps = saved.Where(i => !positions.ContainsKey(i.Identity)).Select(At).ToList();
        if (reserved.Count != originals.Count || known.Count != saved.Count)
            throw new InvalidOperationException("存档中存在重复的图标或位置，未移动图标。");

        bool On(Monitor screen, Cell p) =>
            p.X >= screen.X - profile.Left && p.X < screen.X - profile.Left + screen.Width &&
            p.Y >= screen.Y - profile.Top && p.Y < screen.Y - profile.Top + screen.Height;
        Monitor? ScreenAt(Cell p) => profile.Screens.FirstOrDefault(screen => On(screen, p));
        if (reserved.Any(p => ScreenAt(p) == null))
            throw new InvalidOperationException("存档位置不在当前屏幕范围内，已取消恢复。");

        // Screen coordinates are relative to the virtual desktop, including
        // displays to the left of or above the primary monitor.
        var grid = new List<Cell>();
        foreach (var screen in profile.Screens)
        {
            var area = profile.WorkAreas.GetValueOrDefault(screen.DeviceName) ??
                new WorkArea(screen.X, screen.Y, screen.X + screen.Width, screen.Y + screen.Height);
            int left = area.Left - profile.Left, top = area.Top - profile.Top;
            var samples = current.Where(i => On(screen, At(i))).ToList();
            if (samples.Count == 0) samples = saved.Where(i => On(screen, At(i))).ToList();
            int ox = samples.Count == 0 ? 0 : DesktopGrid.Offset(samples.Select(i => i.X - left), dx);
            int oy = samples.Count == 0 ? 0 : DesktopGrid.Offset(samples.Select(i => i.Y - top), dy);
            for (int x = left; x + dx <= area.Right - profile.Left; x += dx)
                for (int y = top; y + dy <= area.Bottom - profile.Top; y += dy)
                    grid.Add(new(x + ox, y + oy));
        }

        // Off-grid anchors near the same cell also constitute a collision.
        bool Close(Cell a, Cell b) =>
            Math.Abs((long)a.X - b.X) * 2 < dx && Math.Abs((long)a.Y - b.Y) * 2 < dy;
        bool Free(Cell p) => !reserved.Any(q => Close(p, q));
        bool IsGap(Cell p) => gaps.Any(q => Close(p, q));
        var extras = new List<DesktopIcon>();
        var displaced = new List<DesktopIcon>();
        foreach (var extra in current.Where(i => !known.Contains(i.Identity)))
        {
            var p = At(extra);
            if (Free(p) && !IsGap(p) && ScreenAt(p) != null)
            {
                // Reserve ALL unaffected extras before picking any free cell.
                reserved.Add(p);
                extras.Add(extra);
            }
            else displaced.Add(extra);
        }

        var free = grid.Where(Free).ToList();
        foreach (var extra in displaced.OrderBy(i => i.Identity, Names))
        {
            var from = At(extra);
            var home = ScreenAt(from);
            // Leave deleted icons' slots empty unless the desktop is full.
            var target = free.OrderBy(IsGap)
                .ThenBy(p => home != null && !On(home, p))
                .ThenBy(p => Distance(from, p))
                .ThenBy(p => Math.Abs(p.X - from.X))
                .Select(p => (Cell?)p).FirstOrDefault();
            if (target is not Cell dest)
                throw new InvalidOperationException("没有足够的空位安置新增图标，未移动桌面。请先腾出空间。");
            free.Remove(dest);
            reserved.Add(dest);
            extras.Add(extra with { X = dest.X, Y = dest.Y });
        }

        var moves = new List<DesktopIcon>();
        var pending = extras.Concat(originals).Where(i => positions[i.Identity] != At(i)).ToList();
        var occupied = positions.Values.CountBy(p => p).ToDictionary();
        // An extra a couple of pixels off the grid can still block a saved
        // position. Clear it before putting the original icon back.
        var blockers = displaced.ToDictionary(i => i.Identity, At, Names);
        void Place(DesktopIcon icon)
        {
            blockers.Remove(icon.Identity);
            var old = positions[icon.Identity];
            if (--occupied[old] == 0) occupied.Remove(old);
            positions[icon.Identity] = At(icon);
            occupied[At(icon)] = occupied.GetValueOrDefault(At(icon)) + 1;
            moves.Add(icon);
        }

        while (pending.Count != 0)
        {
            int ready = pending.FindIndex(i => !occupied.ContainsKey(At(i)) &&
                !blockers.Values.Any(p => Close(p, At(i))));
            if (ready < 0)
            {
                var first = pending.FirstOrDefault(i => blockers.ContainsKey(i.Identity)) ?? pending[0];
                var spare = free.FirstOrDefault(p => !occupied.Keys.Any(q => Close(p, q)), new Cell(-1, -1));
                if (spare.X >= 0)
                {
                    Place(first with { X = spare.X, Y = spare.Y });
                    continue;
                }
                // A completely full desktop has no staging cell. Windows may
                // allow temporary overlap. The caller verifies the final state.
                ready = 0;
            }
            Place(pending[ready]);
            pending.RemoveAt(ready);
        }
        return new(originals, extras, moves, saved.Count - originals.Count);
    }

    private static long Distance(Cell a, Cell b)
    {
        long x = (long)a.X - b.X, y = (long)a.Y - b.Y;
        return x * x + y * y;
    }
}
