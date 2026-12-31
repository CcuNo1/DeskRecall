namespace DesktopLayoutAssistant;

// Targets are final positions. Moves may also contain a temporary parking move
// when two or more icons are occupying each other's targets.
internal sealed record RestorePlan(List<DesktopIcon> Originals, List<DesktopIcon> Extras,
    int Missing, (int Width, int Height) Spacing)
{
    private List<Cell> SpareCells { get; init; } = [];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly record struct Cell(int X, int Y);
    private static Cell At(DesktopIcon icon) => new(icon.X, icon.Y);

    public static RestorePlan Build(DisplayProfile profile, List<DesktopIcon> saved,
        List<DesktopIcon> current, (int Width, int Height) spacing)
    {
        var (dx, dy) = spacing;
        if (dx < 16 || dy < 16) throw new InvalidOperationException("无法读取桌面图标间距，未移动图标。");
        if (saved.Any(i => i.ParsingName == null) && current.Any(i => i.ParsingName != null))
            throw new InvalidOperationException("旧存档缺少完整图标标识，请先重新保存布局。");
        var positions = current.ToDictionary(i => i.Identity, At, Names);
        var known = saved.Select(i => i.Identity).ToHashSet(Names);
        var originals = saved.Where(i => positions.ContainsKey(i.Identity)).ToList();
        if (originals.Count == 0)
            throw new InvalidOperationException("没有匹配到存档中的图标，已保留当前桌面。");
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

        return new(originals, extras, saved.Count - originals.Count, spacing) { SpareCells = free };
    }

    // Preflight all three phases. Every destination is fixed across retries.
    public List<List<DesktopIcon>> Stages(List<DesktopIcon> current)
    {
        var positions = current.ToDictionary(i => i.Identity, At, Names);
        var occupied = positions.Values.CountBy(p => p).ToDictionary();
        bool Empty(Cell p) => !occupied.Keys.Any(q =>
            Math.Abs((long)p.X - q.X) * 2 < Spacing.Width && Math.Abs((long)p.Y - q.Y) * 2 < Spacing.Height);
        Cell Spare()
        {
            foreach (var p in SpareCells)
                if (Empty(p)) return p;
            throw new InvalidOperationException("桌面没有足够的临时空位。请先腾出空间，再恢复布局。");
        }

        void Place(List<DesktopIcon> moves, DesktopIcon icon)
        {
            var old = positions[icon.Identity];
            if (--occupied[old] == 0) occupied.Remove(old);
            positions[icon.Identity] = At(icon);
            occupied.Add(At(icon), 1);
            moves.Add(icon);
        }

        var clear = new List<DesktopIcon>();
        foreach (var extra in Extras)
        {
            var p = positions[extra.Identity];
            if (!Originals.Any(i => Math.Abs((long)i.X - p.X) * 2 < Spacing.Width &&
                                    Math.Abs((long)i.Y - p.Y) * 2 < Spacing.Height)) continue;
            var dest = Empty(At(extra)) ? At(extra) : Spare();
            Place(clear, extra with { X = dest.X, Y = dest.Y });
        }

        List<DesktopIcon> Order(List<DesktopIcon> targets)
        {
            var moves = new List<DesktopIcon>();
            var pending = targets.Where(i => positions[i.Identity] != At(i)).ToList();
            while (pending.Count > 0)
            {
                int ready = pending.FindIndex(i => !occupied.ContainsKey(At(i)));
                if (ready < 0)
                {
                    var temp = Spare();
                    Place(moves, pending[0] with { X = temp.X, Y = temp.Y });
                    continue;
                }
                Place(moves, pending[ready]);
                pending.RemoveAt(ready);
            }
            return moves;
        }
        return [clear, Order(Originals), Order(Extras)];
    }

    public List<DesktopIcon> Execute(IDesktop desktop, List<DesktopIcon> before,
        List<List<DesktopIcon>> stages, Func<List<DesktopIcon>> snapshot)
    {
        var actual = before;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var expected = actual.ToDictionary(i => i.Identity, At, Names);
            if (attempt != 0) stages = Stages(actual);
            foreach (var stage in stages)
            {
                if (stage.Count == 0) continue;
                desktop.MoveItems(actual, stage);
                foreach (var move in stage) expected[move.Identity] = At(move);
                actual = snapshot();
                if (actual.Count != expected.Count || !actual.Select(i => i.Identity).ToHashSet(Names).SetEquals(expected.Keys))
                    throw new InvalidOperationException("恢复期间桌面项目发生了变化，请检查新增或删除的文件。");
                // Never start the next phase on the assumption that Explorer
                // accepted the moves. Replan once from the actual coordinates.
                if (actual.Any(i => At(i) != expected[i.Identity])) break;
            }
            if (actual.All(i => At(i) == expected[i.Identity])) break;
        }
        return actual;
    }

    private static long Distance(Cell a, Cell b)
    {
        long x = (long)a.X - b.X, y = (long)a.Y - b.Y;
        return x * x + y * y;
    }
}
