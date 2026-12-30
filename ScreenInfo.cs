using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DesktopLayoutAssistant;

// Display information is separate from the saved layout key. A change in Hz
// or in the monitor's friendly name must not invalidate a saved layout.
internal record ScreenInfo(string Device, string Model, int Width, int Height,
    double Hz, bool Active, string Source)
{
    public string Id => Device.StartsWith(@"\\.\", StringComparison.Ordinal) ? Device[4..] : Device;
    public string Resolution => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "未知";
    public string Ratio => DisplayProfile.Aspect(Width, Height);
    public string Rate => Hz > 1 ? $"{Hz:0.##} Hz" : "未知";
    public string Summary => $"{Id}  ·  {Model}\n{Source}\n分辨率  {Resolution}    比例  {Ratio}\n刷新率  {Rate}";

    public static int Number(string device)
    {
        const string prefix = @"\\.\DISPLAY";
        return device.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(device.AsSpan(prefix.Length), out int number) ? number : 0;
    }

    public static List<ScreenInfo> Read(DisplayProfile current)
    {
        var screens = new List<ScreenInfo>();
        var adapter = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>() };
        for (int i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            var monitor = new DeviceInfo { Size = adapter.Size };
            // Request the monitor interface name so the EDID belongs to this
            // exact instance, including for two monitors of the same model.
            for (int j = 0; EnumDisplayDevices(adapter.Name, j, ref monitor, 1); j++)
            {
                var path = monitor.Interface.Split('#');
                var edid = path.Length >= 3 ? ReadEdid(path[1], path[2]) : null;
                var model = edid?.Name ?? (path.Length >= 3 ? path[1] : monitor.Label);
                var active = current.Screens.FirstOrDefault(s => s.DeviceName == adapter.Name);
                bool hasRate = current.Rates.TryGetValue(monitor.Interface, out var actual);
                if (hasRate && active == null && current.Mode == "双屏复制") active = current.Primary;
                if (active != null && ((monitor.Flags & 1) != 0 || hasRate))
                {
                    var mode = new Settings { Size = (short)Marshal.SizeOf<Settings>() };
                    double rate = EnumDisplaySettings(adapter.Name, -1, ref mode) ? mode.Rate : 0;
                    if (hasRate) rate = actual;
                    screens.Add(new(adapter.Name, model, active.Width, active.Height, rate, true,
                        current.Mode == "双屏复制" ? "当前输出 · 复制" :
                        active.Primary ? "当前输出 · 主屏" : "当前输出 · 副屏"));
                }
                else
                {
                    screens.Add(new(adapter.Name, model, edid?.Width ?? 0, edid?.Height ?? 0,
                        edid?.Hz ?? 0, false, edid == null ? "当前未输出" : "未输出 · 面板首选模式"));
                }
            }
        }
        foreach (var s in current.Screens)
            if (!screens.Any(m => m.Device == s.DeviceName && m.Active))
            {
                var mode = new Settings { Size = (short)Marshal.SizeOf<Settings>() };
                var existing = screens.FindIndex(m => m.Device == s.DeviceName);
                var entry = new ScreenInfo(s.DeviceName, existing >= 0 ? screens[existing].Model : "型号未知",
                    s.Width, s.Height, EnumDisplaySettings(s.DeviceName, -1, ref mode) ? mode.Rate : 0, true, "当前输出");
                if (existing < 0) screens.Add(entry);
                else screens[existing] = entry;
            }
        return screens.OrderByDescending(m => m.Active).ThenBy(m => Number(m.Device)).Take(2).ToList();
    }

    private record Panel(string? Name, int Width, int Height, double Hz);
    private static Panel? ReadEdid(string model, string instance)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{model}\{instance}\Device Parameters");
            if (key?.GetValue("EDID") is not byte[] data || data.Length < 128 ||
                data.Take(128).Sum(b => (int)b) % 256 != 0) return null;
            string? name = null;
            for (int p = 54; p <= 108; p += 18)
                if (data[p] == 0 && data[p + 1] == 0 && data[p + 3] == 0xfc)
                    name = Encoding.ASCII.GetString(data, p + 5, 13).Trim('\0', ' ', '\n', '\r');
            // First detailed timing of the EDID base block, in 10 kHz units.
            double pixelClock = BitConverter.ToUInt16(data, 54) * 10000d;
            if (pixelClock == 0 || (data[24] & 2) == 0) return null;
            int w = data[56] + ((data[58] & 0xf0) << 4);
            int h = data[59] + ((data[61] & 0xf0) << 4);
            int totalX = w + data[57] + ((data[58] & 15) << 8);
            int totalY = h + data[60] + ((data[61] & 15) << 8);
            return w > 0 && h > 0 ? new(name, w, h, pixelClock / (totalX * totalY)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceInfo
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Label;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Interface;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Settings
    {
        [FieldOffset(68)] public short Size;
        [FieldOffset(184)] public int Rate;
    }
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? name, int index, ref DeviceInfo device, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string name, int index, ref Settings settings);
}
