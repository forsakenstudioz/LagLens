using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LagLens;

internal sealed class InputDevice
{
    public string Key = "";
    public string Name = "";
    /// <summary>keyboard / mouse / touchpad / controller / other</summary>
    public string Kind = "other";
    /// <summary>USB / Bluetooth / Built-in / Software / Unknown</summary>
    public string Link = "Unknown";
    /// <summary>How often the PC asks the device for news, from its USB descriptor (ms). NaN when unknown.</summary>
    public double PollMs = double.NaN;
    /// <summary>The device's main job is input (hides e.g. RGB controllers that also register as a keyboard).</summary>
    public bool Main;
    public readonly HashSet<IntPtr> Handles = new();
}

/// <summary>Lists input devices with Windows' own device APIs. Only descriptors are read; nothing is sent to a device.</summary>
internal static unsafe class InputDevices
{
    [StructLayout(LayoutKind.Sequential)] struct RIDL { public IntPtr h; public uint type; }
    [StructLayout(LayoutKind.Sequential)] struct PROPKEY { public Guid fmt; public uint pid; }

    [DllImport("user32.dll")] static extern uint GetRawInputDeviceList(RIDL* list, ref uint n, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr h, uint cmd, void* data, ref uint size);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint node, char* buf, int len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint node, PROPKEY* key, out uint type, byte* buf, ref uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(Guid* cls, string id, char* buf, uint len, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr h, uint code, byte* inBuf, uint inLen, byte* outBuf, uint outLen, out uint ret, IntPtr ov);

    static readonly Guid DevProps = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    static readonly PROPKEY BusName = new() { fmt = new("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), pid = 4 };
    static readonly PROPKEY Friendly = new() { fmt = DevProps, pid = 14 }, Desc = new() { fmt = DevProps, pid = 2 }, Address = new() { fmt = DevProps, pid = 30 };

    public static List<InputDevice> List()
    {
        var map = new Dictionary<string, InputDevice>();
        uint n = 0;
        GetRawInputDeviceList(null, ref n, (uint)sizeof(RIDL));
        if (n == 0) return new();
        var arr = new RIDL[n + 8];
        n = (uint)arr.Length;
        uint got;
        fixed (RIDL* p = arr) got = GetRawInputDeviceList(p, ref n, (uint)sizeof(RIDL));
        if (got == uint.MaxValue) return new();
        for (int i = 0; i < got; i++)
        {
            try { Add(map, arr[i]); }
            catch (Exception e) { Log.Warn("input device: " + e.Message); }
        }
        return map.Values.ToList();
    }

    static void Add(Dictionary<string, InputDevice> map, RIDL r)
    {
        string kind;
        if (r.type == 0) kind = "mouse";
        else if (r.type == 1) kind = "keyboard";
        else
        {
            uint* info = stackalloc uint[8];
            info[0] = 32;
            uint sz = 32;
            if (GetRawInputDeviceInfoW(r.h, 0x2000000b, info, ref sz) == uint.MaxValue) return;
            ushort page = (ushort)(info[5] & 0xFFFF), usage = (ushort)(info[5] >> 16);
            if (page != 1 || usage is not (4 or 5 or 8)) return;
            kind = "controller";
        }

        uint len = 0;
        GetRawInputDeviceInfoW(r.h, 0x20000007, null, ref len);
        if (len is 0 or > 2048) return;
        var buf = new char[len + 1];
        fixed (char* p = buf) if (GetRawInputDeviceInfoW(r.h, 0x20000007, p, ref len) == uint.MaxValue) return;
        // \\?\HID#VID_1532&PID_0098&MI_00#9&358eae13&0&0000#{guid} → HID\VID_1532&PID_0098&MI_00\9&358eae13&0&0000
        var parts = new string(buf).TrimEnd('\0').Split('#');
        if (parts.Length < 3) return;
        string id = parts[0].Replace(@"\\?\", "") + "\\" + parts[1] + "\\" + parts[2];
        string up = id.ToUpperInvariant();
        if (up.Contains("RDP_") || up.StartsWith("ROOT\\")) return;

        var vp = Regex.Match(up, @"VID[_&]([0-9A-F]{4,8}).{0,1}PID[_&]([0-9A-F]{4})");
        string key = vp.Success ? vp.Groups[1].Value + ":" + vp.Groups[2].Value : parts[1].Split('&')[0].ToUpperInvariant();
        var chain = Chain(id);
        var usbIf = chain.FirstOrDefault(c => c.id.StartsWith(@"USB\VID_"));
        var usb = chain.FirstOrDefault(c => c.id.StartsWith(@"USB\VID_") && !c.id.Contains("&MI_"));
        bool bt = chain.Any(c => c.id.StartsWith("BTH"));
        bool acpi = !bt && usb.id == null && chain.Any(c => c.id.StartsWith("ACPI\\"));
        if (kind == "mouse" && acpi && up.StartsWith("HID\\")) kind = "touchpad";

        // The first collection of the first interface says what the device mainly is.
        bool first = (!up.Contains("&MI_") || up.Contains("&MI_00")) && (!up.Contains("&COL") || up.Contains("&COL01"));
        if (!map.TryGetValue(key, out var d))
        {
            map[key] = d = new InputDevice { Key = key, Kind = kind, Link = bt ? "Bluetooth" : usb.id != null ? "USB" : acpi ? "Built-in" : "Unknown" };
            string? name = usb.id != null ? Text(usb.node, BusName) ?? Text(usb.node, Friendly) : null;
            if (bt) name = chain.Where(c => c.id.StartsWith("BTH")).Select(c => Text(c.node, Friendly)).LastOrDefault(x => x != null && !x.Contains("Enumerator") && !x.Contains("Wireless Bluetooth"));
            if (acpi) name = kind == "keyboard" ? "Built-in keyboard" : kind == "touchpad" ? "Touchpad" : null;
            if (string.IsNullOrWhiteSpace(name) && chain.Count > 0) name = Text(chain[0].node, Friendly) ?? Text(chain[0].node, Desc);
            d.Name = string.IsNullOrWhiteSpace(name) ? char.ToUpper(kind[0]) + kind[1..] : name.Trim();
        }
        d.Handles.Add(r.h);
        if (first && !d.Main) { d.Main = true; d.Kind = kind; }
        if (usb.id != null && (double.IsNaN(d.PollMs) || first))
        {
            var mi = Regex.Match(usbIf.id ?? "", "&MI_([0-9A-F]{2})");
            try
            {
                double ms = UsbPoll(usb.node, mi.Success ? Convert.ToInt32(mi.Groups[1].Value, 16) : 0);
                if (!double.IsNaN(ms)) d.PollMs = ms;
            }
            catch (Exception e) { Log.Warn("usb descriptor: " + e.Message); }
        }
    }

    static List<(uint node, string id)> Chain(string id)
    {
        var l = new List<(uint, string)>();
        if (CM_Locate_DevNodeW(out var node, id, 0) != 0) return l;
        for (int i = 0; i < 8; i++)
        {
            l.Add((node, Id(node)));
            if (CM_Get_Parent(out node, node, 0) != 0) break;
        }
        return l;
    }

    static string Id(uint node)
    {
        char* b = stackalloc char[256];
        return CM_Get_Device_IDW(node, b, 256, 0) == 0 ? new string(b).ToUpperInvariant() : "";
    }

    static string? Text(uint node, PROPKEY key)
    {
        byte* b = stackalloc byte[512];
        uint sz = 510;
        if (CM_Get_DevNode_PropertyW(node, &key, out var type, b, ref sz, 0) != 0 || type != 0x12) return null;
        b[sz] = b[sz + 1] = 0;
        var s = new string((char*)b);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    /// <summary>Reads the polling interval of the interface's interrupt-in endpoint from the device's USB configuration descriptor.</summary>
    static double UsbPoll(uint usbNode, int iface)
    {
        uint port; uint sz = 4;
        var addr = Address;
        if (CM_Get_DevNode_PropertyW(usbNode, &addr, out _, (byte*)&port, ref sz, 0) != 0 || CM_Get_Parent(out var hub, usbNode, 0) != 0) return double.NaN;
        var cls = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        char* path = stackalloc char[1024];
        path[0] = '\0';
        if (CM_Get_Device_Interface_ListW(&cls, Id(hub), path, 1024, 0) != 0 || path[0] == 0) return double.NaN;
        var h = CreateFileW(new string(path), 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return double.NaN;
        try
        {
            const int N = 2048;
            var data = new byte[N];
            fixed (byte* b = data)
            {
                *(uint*)b = port;
                if (!DeviceIoControl(h, 0x220448, b, N, b, N, out _, IntPtr.Zero)) return double.NaN; // node connection information
                int speed = b[23];
                Array.Clear(data);
                *(uint*)b = port;
                b[4] = 0x80; b[5] = 6; b[7] = 2; *(ushort*)(b + 10) = N - 12;               // GET_DESCRIPTOR(configuration)
                if (!DeviceIoControl(h, 0x220410, b, N, b, N, out var ret, IntPtr.Zero)) return double.NaN;
                return PollFromDescriptor(new ReadOnlySpan<byte>(b + 12, (int)Math.Max(0, (long)ret - 12)), iface, speed);
            }
        }
        finally { Native.CloseHandle(h); }
    }

    /// <summary>speed: 0 low, 1 full, 2 high, 3 super.</summary>
    public static double PollFromDescriptor(ReadOnlySpan<byte> d, int iface, int speed)
    {
        int cur = -1;
        for (int i = 0; i + 2 <= d.Length && d[i] >= 2; i += d[i])
        {
            if (i + d[i] > d.Length) break;
            if (d[i + 1] == 4 && d[i] >= 9) cur = d[i + 2];
            else if (d[i + 1] == 5 && d[i] >= 7 && cur == iface && (d[i + 2] & 0x80) != 0 && (d[i + 3] & 3) == 3)
            {
                int v = Math.Max(1, (int)d[i + 6]);
                if (speed >= 2) return 0.125 * (1 << (Math.Min(v, 16) - 1));
                // Windows polls slow/full-speed devices at the next power of two below what they ask for (10 ms → 8 ms), at most every 32 ms.
                int p = 1;
                while (p * 2 <= Math.Min(v, 32)) p *= 2;
                return p;
            }
        }
        return double.NaN;
    }
}

/// <summary>Windows settings and the sound output, which also add delay.</summary>
internal static unsafe class InputSettings
{
    [StructLayout(LayoutKind.Sequential)] struct FILTERKEYS { public uint cb, flags, wait, delay, repeat, bounce; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint p, void* v, uint ini);

    public static (bool accel, int speed) Mouse()
    {
        int* m = stackalloc int[3];
        m[2] = 0;
        int speed = 10;
        SystemParametersInfoW(3, 0, m, 0);
        SystemParametersInfoW(0x70, 0, &speed, 0);
        return (m[2] != 0, speed);
    }

    /// <summary>Filter Keys: Windows itself holds back key presses. Returns the added ms (0 = off).</summary>
    public static (bool on, int ms) FilterKeys()
    {
        var f = new FILTERKEYS { cb = (uint)sizeof(FILTERKEYS) };
        SystemParametersInfoW(0x32, f.cb, &f, 0);
        return ((f.flags & 1) != 0, (int)Math.Max(f.wait, f.bounce));
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { void EnumAudioEndpoints(); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice dev); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { void Activate(); [PreserveSig] int OpenPropertyStore(int mode, out IPropertyStore store); }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { void GetCount(); void GetAt(); [PreserveSig] int GetValue(PROPERTYKEY* key, PROPVARIANT* v); }
    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmt; public uint pid; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(PROPVARIANT* v);

    /// <summary>The default sound output and whether it is Bluetooth.</summary>
    public static (string name, bool bluetooth)? Audio()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(0, 0, out var dev) != 0 || dev.OpenPropertyStore(0, out var ps) != 0) return null;
            string Get(uint pid)
            {
                var k = new PROPERTYKEY { fmt = new("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = pid };
                PROPVARIANT v = default;
                if (ps.GetValue(&k, &v) != 0) return "";
                var s = v.vt == 31 ? Marshal.PtrToStringUni(v.p) ?? "" : "";
                PropVariantClear(&v);
                return s;
            }
            return (Get(14), Get(24).StartsWith("BTH", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) { Log.Warn("audio output: " + e.Message); return null; }
    }
}
