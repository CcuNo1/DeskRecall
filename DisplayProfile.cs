using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DesktopLayoutAssistant;

internal record Monitor(string DeviceName, int X, int Y, int Width, int Height, bool Primary, uint Dpi);
internal record DisplayProfile(string Mode, Monitor[] Screens, string Targets)
{
    public Monitor Primary => Screens.First(s => s.Primary);
    public Dictionary<string, WorkArea> WorkAreas { get; } = new();
    public int Left => Screens.Min(s => s.X);
    public int Top => Screens.Min(s => s.Y);
    public int Width => Screens.Max(s => s.X + s.Width) - Left;
    public int Height => Screens.Max(s => s.Y + s.Height) - Top;
    public string Key => JsonSerializer.Serialize(new { Mode, Screens, Targets });
    // First releases used a hash of the monitor bounds without DPI.
    public string OldKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(Screens.Select(s => new { s.DeviceName, s.X, s.Y, s.Width, s.Height, s.Primary })))));
    public string Ratio => Aspect(Primary.Width, Primary.Height);
    public Dictionary<string, double> Rates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static string Aspect(int width, int height)
    {
        if (width <= 0 || height <= 0) return "未知";
        var a = width;
        var b = height;
        while (b != 0) (a, b) = (b, a % b);
        return (width / a, height / a) switch
        {
            (8, 5) => "16:10",
            (43, 18) or (64, 27) => "21:9",
            var (w, h) => $"{w}:{h}"
        };
    }

    public static DisplayProfile Current()
    {
        var all = new List<Monitor>();
        var workAreas = new Dictionary<string, WorkArea>();
        if (!EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new Info { Size = Marshal.SizeOf<Info>() };
            if (!GetMonitorInfo(handle, ref info)) return false;
            if (GetDpiForMonitor(handle, 0, out uint dpi, out _) != 0) dpi = 96;
            var r = info.Bounds;
            workAreas[info.Device] = new(info.Work.X, info.Work.Y, info.Work.Right, info.Work.Bottom);
            all.Add(new(info.Device, r.X, r.Y, r.Right - r.X, r.Bottom - r.Y, (info.Flags & 1) != 0, dpi));
            return true;
        }, 0) || !all.Any(s => s.Primary)) throw new InvalidOperationException("未检测到主屏幕，请等待显示器连接稳定。");

        const uint active = 2;
        var error = GetDisplayConfigBufferSizes(active, out uint count, out uint modes);
        if (error != 0) throw new Win32Exception(error);
        var paths = new DisplayPath[count];
        error = QueryDisplayConfig(active, ref count, paths, ref modes, new ModeInfo[modes], 0);
        if (error != 0) throw new Win32Exception(error);
        if (count == 0) throw new InvalidOperationException("正在切换显示器，请稍后重试。");
        var targets = paths.Take((int)count).OrderBy(p => p.Target).ToList();
        // Preserve the original storage key. UI labels come from the Windows
        // device numbers, not the connector type (which can be unknown).
        var mode = all.Count > 1 ? "双屏扩展" : count > 1 ? "双屏复制"
            : targets[0].Technology is -2147483648 or 11 or 13 or 6 ? "笔记本" : "外接显示器";
        var profile = new DisplayProfile(mode, all.OrderBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase).ToArray(),
            string.Join(",", targets.Select(p => $"{p.Source}/{p.Technology}/{p.Target}/{p.Rotation}")));
        foreach (var entry in workAreas) profile.WorkAreas[entry.Key] = entry.Value;
        foreach (var target in targets)
        {
            if (target.Denominator == 0 || target.Numerator == 0) continue;
            var info = new TargetName
            {
                Type = 2,
                Size = Marshal.SizeOf<TargetName>(),
                Adapter = target.Adapter,
                Target = target.Target
            };
            if (DisplayConfigGetDeviceInfo(ref info) == 0 && !string.IsNullOrEmpty(info.Path))
                profile.Rates[info.Path] = (double)target.Numerator / target.Denominator;
        }
        return profile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int X, Y, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Info
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    // DISPLAYCONFIG_PATH_INFO and DISPLAYCONFIG_MODE_INFO for Windows x64.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DisplayPath
    {
        [FieldOffset(8)] public uint Source;
        [FieldOffset(20)] public long Adapter;
        [FieldOffset(28)] public uint Target;
        [FieldOffset(36)] public int Technology;
        [FieldOffset(40)] public uint Rotation;
        [FieldOffset(48)] public uint Numerator;
        [FieldOffset(52)] public uint Denominator;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public int Type, Size;
        public long Adapter;
        public uint Target, Flags, Technology, EdidIds, Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Model;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
    }
    [DllImport("user32")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo { [FieldOffset(0)] public uint Type; }
    private delegate bool Callback(nint handle, nint dc, nint rect, nint data);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, Callback callback, nint data);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref Info info);
    [DllImport("shcore")] private static extern int GetDpiForMonitor(nint h, int type, out uint x, out uint y);
    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] DisplayPath[] paths, ref uint modes, [Out] ModeInfo[] data, nint topology);
}
