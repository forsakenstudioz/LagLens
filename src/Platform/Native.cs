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
    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO { public int cb; public uint flags; public IntPtr active, focus, capture, menu, move, caret; public RECT rc; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO g);

    /// <summary>The keyboard focus is in a window of this process itself (not in its embedded browser).</summary>
    public static bool OwnFocus()
    {
        var g = new GUITHREADINFO { cb = sizeof(GUITHREADINFO) };
        if (!GetGUIThreadInfo(0, ref g) || g.focus == IntPtr.Zero) return false;
        GetWindowThreadProcessId(g.focus, out var pid);
        return pid == (uint)Environment.ProcessId;
    }
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hwnd, char* buf, int max);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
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
