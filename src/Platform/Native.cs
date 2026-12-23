using System.Runtime.InteropServices;

namespace LagLens;

[StructLayout(LayoutKind.Sequential)]
internal struct RECT { public int Left, Top, Right, Bottom; }

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

[StructLayout(LayoutKind.Sequential)]
internal struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PROCESSENTRY32W
{
    public uint dwSize;
    public uint cntUsage;
    public uint th32ProcessID;
    public IntPtr th32DefaultHeapID;
    public uint th32ModuleID;
    public uint cntThreads;
    public uint th32ParentProcessID;
    public int pcPriClassBase;
    public uint dwFlags;
    public fixed char szExeFile[260];
}

internal static unsafe class Native
{
    public const int ERROR_ALREADY_EXISTS = 183;
    public const int ERROR_ACCESS_DENIED = 5;
    public const uint SYNCHRONIZE = 0x00100000;
    public const uint EVENT_MODIFY_STATE = 0x0002;

    // ---- kernel32 ----
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool Process32FirstW(IntPtr snap, PROCESSENTRY32W* pe);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool Process32NextW(IntPtr snap, PROCESSENTRY32W* pe);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateEventW(SECURITY_ATTRIBUTES* sa, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr OpenEventW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetEvent(IntPtr h);
    [DllImport("kernel32.dll")]
    public static extern IntPtr LocalFree(IntPtr p);
    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    public static extern bool SetProcessWorkingSetSize(IntPtr proc, nint min, nint max);

    // ---- advapi32 (security / services) ----
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, IntPtr size);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool EnumServicesStatusExW(IntPtr scm, int infoLevel, uint serviceType, uint serviceState,
        byte* buffer, uint bufSize, out uint needed, out uint returned, ref uint resume, string? group);
    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool CloseServiceHandle(IntPtr h);

    // ---- user32 / shell32 / dwmapi ----
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hwnd, char* buf, int max);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> cb, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(IntPtr h, char* buf, int max);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ---- iphlpapi ----
    [DllImport("iphlpapi.dll")] public static extern int GetBestInterface(uint destAddr, out uint ifIndex);

    // ---- wlanapi ----
    [DllImport("wlanapi.dll")] public static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] public static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] public static extern uint WlanQueryInterface(IntPtr handle, Guid* ifGuid, uint opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, out int valueType);
    [DllImport("wlanapi.dll")] public static extern uint WlanGetNetworkBssList(IntPtr handle, Guid* ifGuid, IntPtr ssid, int bssType,
        int securityEnabled, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] public static extern void WlanFreeMemory(IntPtr p);

    /// <summary>Trim the working set after the dashboard closes so the tray app stays small.</summary>
    public static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
        }
        catch { }
    }

    [UnmanagedCallersOnly]
    static int CollectWindow(IntPtr h, IntPtr p)
    {
        ((List<IntPtr>)GCHandle.FromIntPtr(p).Target!).Add(h);
        return 1;
    }

    /// <summary>
    /// Owner and title of every normal app window (what Alt+Tab shows), front to back. Titles come from the window
    /// manager, so no message is sent to the app and no handle to its process is opened.
    /// </summary>
    public static List<(uint pid, string title)> AppWindows()
    {
        var all = new List<IntPtr>();
        var gc = GCHandle.Alloc(all);
        try { EnumWindows(&CollectWindow, GCHandle.ToIntPtr(gc)); }
        finally { gc.Free(); }
        var res = new List<(uint, string)>();
        char* buf = stackalloc char[256];
        foreach (var h in all)
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) continue;            // GW_OWNER: dialogs of another window
            if ((GetWindowLongPtrW(h, -20) & 0x80) != 0) continue;                          // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked == 2) continue; // suspended Store apps
            int n = InternalGetWindowText(h, buf, 256);
            if (n <= 0) continue;
            var title = new string(buf, 0, n);
            GetWindowThreadProcessId(h, out var pid);
            // Store apps sit inside a frame window that belongs to Windows; the app itself owns the inner window.
            var inner = FindWindowExW(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (inner != IntPtr.Zero) GetWindowThreadProcessId(inner, out pid);
            res.Add((pid, title));
        }
        return res;
    }

    /// <summary>
    /// Foreground window owner and whether it covers its whole monitor (full screen or borderless).
    /// Uses only window-manager calls: no handle to the other process is ever opened.
    /// </summary>
    public static (uint pid, bool fullscreen) Foreground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return (0, false);
        GetWindowThreadProcessId(h, out var pid);
        char* cls = stackalloc char[64];
        int n = GetClassNameW(h, cls, 64);
        var c = new string(cls, 0, Math.Max(0, n));
        if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow") return (pid, false);
        bool full = false;
        if (GetWindowRect(h, out var r))
        {
            var mon = MonitorFromWindow(h, 2);
            var mi = new MONITORINFO { cbSize = sizeof(MONITORINFO) };
            if (mon != IntPtr.Zero && GetMonitorInfoW(mon, ref mi))
                full = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
                       r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        }
        if (!full && SHQueryUserNotificationState(out int st) == 0 && st == 3) full = true; // QUNS_RUNNING_D3D_FULL_SCREEN
        return (pid, full);
    }
}
