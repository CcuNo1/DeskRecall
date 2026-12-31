using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace DesktopLayoutAssistant;

internal interface IDesktop
{
    List<DesktopIcon> ReadItems();
    void MoveItems(List<DesktopIcon> before, List<DesktopIcon> moves);
    (int Width, int Height) Spacing();
}

internal sealed record DesktopIcon(string Name, int DuplicateIndex, int X, int Y,
    string? ParsingName = null, string? ShortcutTarget = null)
{
    // A parsing name is an absolute file path or a Shell namespace identifier.
    // Legacy display names are for preview only. Never match them to a live path.
    [JsonIgnore] public string Identity => ParsingName ?? $"{Name}\0{DuplicateIndex}";
    [JsonIgnore] public string FileName => ParsingName != null && Path.IsPathFullyQualified(ParsingName)
        ? Path.GetFileName(ParsingName) : Name;
    [JsonIgnore] public bool IsShortcut => ParsingName?.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) == true;
    public string? Kind { get; init; }
}

internal sealed class IconLayoutService : IDesktop
{
    public List<DesktopIcon> ReadItems()
    {
        using var view = new DesktopView();
        return view.Read();
    }

    public void MoveItems(List<DesktopIcon> before, List<DesktopIcon> moves)
    {
        if (moves.Count == 0) return;
        using var view = new DesktopView();
        var current = view.Read();
        if (current.Count != before.Count || DesktopGrid.Moved(before, current) != 0 ||
            !current.Select(i => i.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(before.Select(i => i.Identity)))
            throw new InvalidOperationException("桌面在准备过程中发生变化，请重新操作。");
        foreach (var move in moves) view.Move(move);
    }

    public (int Width, int Height) Spacing()
    {
        using var view = new DesktopView();
        return view.Spacing();
    }

    public static DesktopIcon WithMetadata(DesktopIcon icon)
    {
        if (icon.ParsingName is not string path) return icon;
        if (!Path.IsPathFullyQualified(path)) return icon with { Kind = "Shell" };
        if (Directory.Exists(path)) return icon with { Kind = "Folder" };
        if (!icon.IsShortcut) return icon with { Kind = "File" };
        return icon with { Kind = "Shortcut", ShortcutTarget = DesktopView.ReadShortcut(path) };
    }
}

// Use Shell items for both identification and movement. PIDLs are owned by this
// view for one operation only. Explorer can reorder its indexes at any time.
internal sealed class DesktopView : IDisposable
{
    private readonly IFolderView view;
    private readonly Dictionary<string, nint> items = new(StringComparer.OrdinalIgnoreCase);

    public DesktopView()
    {
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
        object desktop = 0, empty = null!;
        try
        {
            var dispatch = windows.FindWindowSW(ref desktop, ref empty, 8, out _, 1)
                ?? throw new InvalidOperationException("找不到 Windows 桌面。请等待资源管理器加载后重试。");
            try
            {
                Guid service = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID;
                ((IServiceProvider)dispatch).QueryService(ref service, ref iid, out var browser);
                try
                {
                    browser.QueryActiveShellView(out var shellView);
                    view = (IFolderView)shellView;
                }
                finally { Marshal.ReleaseComObject(browser); }
            }
            finally { Marshal.ReleaseComObject(dispatch); }
        }
        finally { Marshal.ReleaseComObject(windows); }
    }

    public List<DesktopIcon> Read()
    {
        view.ItemCount(2, out var count); // SVGIO_ALLVIEW
        var result = new List<DesktopIcon>(count);
        for (int index = 0; index < count; index++)
        {
            view.Item(index, out var pidl);
            if (pidl == 0) throw new InvalidOperationException("桌面项目读取失败，请重试。");
            try
            {
                // The desktop is the namespace root, so its child PIDLs are absolute.
                SHGetNameFromIDList(pidl, 0x80028000, out string path); // SIGDN_DESKTOPABSOLUTEPARSING
                SHGetNameFromIDList(pidl, 0, out string name);
                view.GetItemPosition(pidl, out var p);
                if (string.IsNullOrWhiteSpace(path) || !items.TryAdd(path, pidl))
                    throw new InvalidOperationException("无法区分桌面项目，已停止操作。");
                pidl = 0;
                result.Add(new(name, 0, p.X, p.Y, path));
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        return result;
    }

    public (int, int) Spacing()
    {
        view.GetSpacing(out var spacing);
        return (spacing.X, spacing.Y);
    }

    public bool AutoArrange => view.GetAutoArrange() == 0;

    public void Move(DesktopIcon item)
    {
        var pidl = items[item.Identity];
        var point = new Point { X = item.X, Y = item.Y };
        view.SelectAndPositionItems(1, ref pidl, ref point, 0x80); // SVSI_POSITIONITEM
    }

    public void Dispose()
    {
        foreach (var pidl in items.Values) Marshal.FreeCoTaskMem(pidl);
        items.Clear();
        Marshal.ReleaseComObject(view);
    }

    // Only when saving. Do not resolve, launch or update a shortcut.
    public static string? ReadShortcut(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Offline) != 0) return null;
            var link = (IShellLink)Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("00021401-0000-0000-C000-000000000046"), true)!)!;
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
                var buffer = new System.Text.StringBuilder(32768);
                link.GetPath(buffer, buffer.Capacity, 0, 4);
                return buffer.Length == 0 ? null : buffer.ToString();
            }
            finally { Marshal.ReleaseComObject(link); }
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetNameFromIDList(nint pidl, uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int length, nint data, uint flags);
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        void Count(); void Item(); void NewEnum(); void Register(); void RegisterPending();
        void Revoke(); void OnNavigate(); void OnActivated();
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object location, ref object root, int type, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid iid, out IShellBrowser browser);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
        void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
        void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder();
        void Item(int index, out nint pidl);
        void ItemCount(uint flags, out int count);
        void Items(); void GetSelectionMarkedItem(); void GetFocusedItem();
        void GetItemPosition(nint pidl, out Point point);
        void GetSpacing(out Point point);
        void GetDefaultSpacing(); [PreserveSig] int GetAutoArrange(); void SelectItem();
        void SelectAndPositionItems(uint count, ref nint pidl, ref Point point, uint flags);
    }
}
