using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace DesktopLayoutAssistant;

internal interface IDesktop
{
    List<DesktopIcon> ReadItems();
    RestoreResult Restore(List<DesktopIcon> saved);
    (int Width, int Height) Spacing();
}

internal sealed record DesktopIcon(string Name, int DuplicateIndex, int X, int Y)
{
    [JsonIgnore]
    public string Identity => $"{Name}\0{DuplicateIndex}";
}

internal sealed record RestoreResult(int Restored, int Missing);

internal sealed class IconLayoutService : IDesktop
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
                    if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("部分图标无法读取，已停止操作。");
                    var occurrence = nameCounts.GetValueOrDefault(name);
                    nameCounts[name] = occurrence + 1;
                    if (SendMessage(view, LvmGetItemPosition, (IntPtr)i, buffer) == 0 ||
                        !ReadProcessMemory(process, buffer, out NativePoint point, Marshal.SizeOf<NativePoint>(), out _))
                        throw new InvalidOperationException("无法读取图标位置，请重试。");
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
        var indexes = current.Select((item, index) => (item, index)).ToDictionary(pair => pair.item.Identity, StringComparer.OrdinalIgnoreCase);
        foreach (var item in saved)
        {
            if (indexes.TryGetValue(item.Identity, out var found) &&
                (found.item.X != item.X || found.item.Y != item.Y))
                SetPosition(found.index, item.X, item.Y);
        }
        var after = ReadItems().ToDictionary(i => i.Identity, StringComparer.OrdinalIgnoreCase);
        int matched = 0, missing = 0;
        foreach (var item in saved)
        {
            if (!after.TryGetValue(item.Identity, out var now)) missing++;
            else if (now.X == item.X && now.Y == item.Y) matched++;
        }
        return new(matched, missing);
    }

    public (int Width, int Height) Spacing()
    {
        int size = (int)SendMessage(FindDesktopView(), LvmFirst + 51, 0, 0);
        return (size & 0xffff, (size >> 16) & 0xffff);
    }

    private static void SetPosition(int index, int x, int y)
    {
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
