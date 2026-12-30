using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DesktopLayoutAssistant;

internal sealed class DesktopTray : IDisposable
{
    private const int Callback = 0x8001;
    private readonly HwndSource source;
    private readonly uint restart = RegisterWindowMessage("TaskbarCreated");
    private IconData data;
    public event Action? DisplayChanged, Open, Menu;
    public bool Available { get; private set; }

    public DesktopTray(HwndSource source)
    {
        this.source = source;
        data = new()
        {
            Size = Marshal.SizeOf<IconData>(),
            Window = source.Handle,
            Id = 1,
            CallbackMessage = Callback,
            Icon = ExtractIcon(0, Environment.ProcessPath!, 0),
            Tip = "DeskRecall · 桌面布局助手"
        };
        if (data.Icon == 1) data.Icon = 0;
        source.AddHook(Hook);
        Add();
    }
    private void Add()
    {
        data.Flags = 7;
        Available = Shell_NotifyIcon(0, ref data);
    }
    public void Notify(string message)
    {
        data.Flags = 16;
        data.Title = "DeskRecall";
        data.Text = message;
        Shell_NotifyIcon(1, ref data);
    }
    private nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == restart) Add();
        if (msg is 0x007e or 0x0219 or 0x02e0) DisplayChanged?.Invoke();
        if (msg == Callback)
        {
            if (l is 0x203 or 0x405) Open?.Invoke();
            if (l == 0x205) { SetForegroundWindow(hwnd); Menu?.Invoke(); }
        }
        return 0;
    }
    public void Dispose()
    {
        source.RemoveHook(Hook);
        Shell_NotifyIcon(2, ref data);
        if (data.Icon != 0) DestroyIcon(data.Icon);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public nint Window;
        public int Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Text;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint Options;
        public Guid Guid;
        public nint BalloonIcon;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint ExtractIcon(nint instance, string exe, uint index);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint command, ref IconData data);
}
