using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Nova.Tools.Native;

public sealed record MonitorBounds(
    int Index,
    string DeviceName,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsPrimary);

public sealed record WindowPlacementInfo(
    nint Handle,
    string Title,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsMinimized,
    bool IsForeground,
    int MonitorIndex);

internal static partial class Win32Interop
{
    public const int INPUT_MOUSE = 0;
    public const int INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    public const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private static bool _dpiInitialized;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;
    public const ushort VK_VOLUME_MUTE = 0xAD;
    public const ushort VK_VOLUME_DOWN = 0xAE;
    public const ushort VK_VOLUME_UP = 0xAF;
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    private static readonly object MonitorCacheLock = new();
    private static List<MonitorBounds>? _cachedMonitors;
    private static DateTime _monitorsCachedAtUtc;
    public const int SW_RESTORE = 9;
    public const uint WM_CLOSE = 0x0010;
    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;
    public const int SRCCOPY = 0x00CC0020;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public int type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    public delegate bool EnumWindowsProc(nint hWnd, nint lParam);
    public delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessDpiAwarenessContext(nint dpiContext);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEX lpmi);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint hWnd, out RECT lpRect);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    public static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BringWindowToTop(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetClipboardData(uint uFormat);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint uFormat, nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    public static partial nint GetDC(nint hWnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint hWnd, nint hDC);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleBitmap(nint hdc, int cx, int cy);

    [LibraryImport("gdi32.dll")]
    public static partial nint SelectObject(nint hdc, nint h);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteObject(nint ho);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, int rop);

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11,
        ["alt"] = 0x12, ["menu"] = 0x12,
        ["shift"] = 0x10,
        ["win"] = 0x5B, ["lwin"] = 0x5B, ["windows"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D,
        ["tab"] = 0x09,
        ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["space"] = 0x20,
        ["backspace"] = 0x08, ["back"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73,
        ["f5"] = 0x74, ["f6"] = 0x75, ["f7"] = 0x76, ["f8"] = 0x77,
        ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B,
        ["prtsc"] = 0x2C, ["printscreen"] = 0x2C
    };

    public static bool TryResolveVirtualKey(string token, out ushort vk)
    {
        var key = token.Trim();
        if (KeyMap.TryGetValue(key, out vk))
            return true;

        if (key.Length == 1)
        {
            var ch = char.ToUpperInvariant(key[0]);
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = ch;
                return true;
            }
        }

        vk = 0;
        return false;
    }

    private static bool IsExtendedKey(ushort vk) =>
        vk is 0x5B or 0x5C or 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E;

    public static void EnsurePerMonitorDpiAwareness()
    {
        if (_dpiInitialized || !OperatingSystem.IsWindows())
            return;

        _dpiInitialized = true;
        try
        {
            SetProcessDpiAwarenessContext((nint)(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        }
        catch
        {
            // Best-effort on older Windows builds
        }
    }

    private static (int AbsX, int AbsY) ToVirtualDesktopAbsolute(int x, int y)
    {
        var vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        var vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        if (vw <= 1 || vh <= 1)
        {
            vx = 0;
            vy = 0;
            vw = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
            vh = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));
        }

        var absX = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        var absY = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        return (Math.Clamp(absX, 0, 65535), Math.Clamp(absY, 0, 65535));
    }

    public static void MoveMouse(int x, int y)
    {
        if (!OperatingSystem.IsWindows())
            return;

        EnsurePerMonitorDpiAwareness();
        var (absX, absY) = ToVirtualDesktopAbsolute(x, y);
        var inputs = new INPUT[]
        {
            new()
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = absX,
                        dy = absY,
                        dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
                    }
                }
            }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void MouseClick(int x, int y, string button = "left")
    {
        if (!OperatingSystem.IsWindows())
            return;

        EnsurePerMonitorDpiAwareness();
        MoveMouse(x, y);
        Thread.Sleep(30); // Let target app hit-test/hover settle before clicking

        var (absX, absY) = ToVirtualDesktopAbsolute(x, y);
        var btn = button.Trim().ToLowerInvariant();
        var moveFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        var cbSize = Marshal.SizeOf<INPUT>();

        if (btn == "right")
        {
            SendInput(1, [new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = MOUSEEVENTF_RIGHTDOWN | moveFlags } } }], cbSize);
            Thread.Sleep(15);
            SendInput(1, [new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = MOUSEEVENTF_RIGHTUP | moveFlags } } }], cbSize);
        }
        else
        {
            var count = btn == "double" ? 2 : 1;
            for (var i = 0; i < count; i++)
            {
                SendInput(1, [new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = MOUSEEVENTF_LEFTDOWN | moveFlags } } }], cbSize);
                Thread.Sleep(15);
                SendInput(1, [new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = MOUSEEVENTF_LEFTUP | moveFlags } } }], cbSize);
                if (i + 1 < count)
                    Thread.Sleep(40);
            }
        }
    }

    public static void MouseScroll(int delta, int? x = null, int? y = null)
    {
        if (!OperatingSystem.IsWindows())
            return;

        EnsurePerMonitorDpiAwareness();
        if (x.HasValue && y.HasValue)
            MoveMouse(x.Value, y.Value);

        var inputs = new INPUT[]
        {
            new()
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = MOUSEEVENTF_WHEEL
                    }
                }
            }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendHotkey(IReadOnlyList<ushort> virtualKeys)
    {
        if (!OperatingSystem.IsWindows() || virtualKeys.Count == 0)
            return;

        var inputs = new List<INPUT>(virtualKeys.Count * 2);
        foreach (var vk in virtualKeys)
        {
            var flags = IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u;
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } }
            });
        }

        var cbSize = Marshal.SizeOf<INPUT>();
        SendInput((uint)inputs.Count, inputs.ToArray(), cbSize);
        Thread.Sleep(15);

        var upInputs = new List<INPUT>(virtualKeys.Count);
        for (var i = virtualKeys.Count - 1; i >= 0; i--)
        {
            var vk = virtualKeys[i];
            var flags = KEYEVENTF_KEYUP | (IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0u);
            upInputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } }
            });
        }

        SendInput((uint)upInputs.Count, upInputs.ToArray(), cbSize);
    }

    public static List<string> SplitLinesForTyping(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        return text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n').ToList();
    }

    public static void TypeUnicodeText(string text)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(text))
            return;

        var cbSize = Marshal.SizeOf<INPUT>();
        var lines = SplitLinesForTyping(text);
        for (var lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            foreach (var ch in lines[lineIdx])
            {
                var pair = new INPUT[]
                {
                    new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } } },
                    new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } }
                };
                SendInput(2, pair, cbSize);
                Thread.Sleep(5);
            }

            if (lineIdx + 1 < lines.Count)
            {
                SendHotkey([0x0D]); // VK_RETURN
                Thread.Sleep(15);
            }
        }
    }

    public static List<MonitorBounds> ListMonitors()
    {
        if (!OperatingSystem.IsWindows())
            return [];

        lock (MonitorCacheLock)
        {
            if (_cachedMonitors is not null && (DateTime.UtcNow - _monitorsCachedAtUtc).TotalSeconds < 3.0)
                return [.. _cachedMonitors];
        }

        var monitors = new List<MonitorBounds>();
        var idx = 0;
        EnumDisplayMonitors(nint.Zero, nint.Zero, (nint hMon, nint _, ref RECT _, nint _) =>
        {
            idx++;
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref info))
            {
                var r = info.rcMonitor;
                monitors.Add(new MonitorBounds(
                    idx,
                    info.szDevice,
                    r.Left,
                    r.Top,
                    r.Right - r.Left,
                    r.Bottom - r.Top,
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        }, nint.Zero);

        lock (MonitorCacheLock)
        {
            _cachedMonitors = [.. monitors];
            _monitorsCachedAtUtc = DateTime.UtcNow;
        }

        return monitors;
    }

    public static List<(nint Handle, string Title)> ListVisibleWindows()
        => ListVisibleWindowsDetailed().Select(w => (w.Handle, w.Title)).ToList();

    public static List<WindowPlacementInfo> ListVisibleWindowsDetailed()
    {
        var result = new List<WindowPlacementInfo>();
        if (!OperatingSystem.IsWindows())
            return result;

        var monitors = ListMonitors();
        var foreground = GetForegroundWindow();

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
                return true;
            var len = GetWindowTextLengthW(hWnd);
            if (len <= 0)
                return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title))
                return true;

            var clsSb = new StringBuilder(128);
            GetClassNameW(hWnd, clsSb, clsSb.Capacity);
            if (IsProtectedShellClass(clsSb.ToString()))
                return true;

            var rect = GetAccurateWindowRect(hWnd);
            var width = Math.Max(0, rect.Right - rect.Left);
            var height = Math.Max(0, rect.Bottom - rect.Top);
            var centerX = rect.Left + width / 2;
            var centerY = rect.Top + height / 2;

            var hostMonitor = monitors.FirstOrDefault(m =>
                centerX >= m.X && centerX < m.X + m.Width &&
                centerY >= m.Y && centerY < m.Y + m.Height);

            result.Add(new WindowPlacementInfo(
                hWnd,
                title,
                rect.Left,
                rect.Top,
                width,
                height,
                IsIconic(hWnd),
                hWnd == foreground,
                hostMonitor?.Index ?? 1));

            return true;
        }, nint.Zero);

        return result;
    }

    private static readonly HashSet<string> ProtectedShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW",
        "DV2ControlHost",
        "TopLevelWindowForOverflowXamlIsland"
    };

    private static readonly HashSet<string> ProtectedShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "dwm",
        "shellexperiencehost",
        "searchhost",
        "startmenuexperiencehost",
        "lockapp",
        "csrss",
        "winlogon",
        "system",
        "idle"
    };

    public static bool IsProtectedShellClass(string? className) =>
        !string.IsNullOrWhiteSpace(className) && ProtectedShellClasses.Contains(className.Trim());

    public static bool IsProtectedShellProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;
        var clean = Path.GetFileNameWithoutExtension(processName.Trim());
        return ProtectedShellProcesses.Contains(clean);
    }

    private static string? TryGetWindowProcessName(nint hWnd)
    {
        try
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0)
                return null;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public static (bool Success, string Message) CloseAppSafely(string target, bool force = false)
    {
        var query = target.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(query))
            return (false, "Missing app name.");

        if (IsProtectedShellProcessName(query))
            return (false, $"Refusing to close protected Windows shell process '{query}'.");

        if (!OperatingSystem.IsWindows())
            return (false, "Window closing is only supported on Windows.");

        var queryStem = Path.GetFileNameWithoutExtension(query);
        var windows = ListVisibleWindowsDetailed();
        var closedWindows = 0;
        var matchedTitles = new List<string>();

        foreach (var win in windows)
        {
            var procName = TryGetWindowProcessName(win.Handle);
            if (IsProtectedShellProcessName(procName))
                continue;

            var titleMatch = win.Title.Contains(query, StringComparison.OrdinalIgnoreCase);
            var procMatch = !string.IsNullOrWhiteSpace(procName) &&
                            (procName.Equals(queryStem, StringComparison.OrdinalIgnoreCase) ||
                             procName.Contains(queryStem, StringComparison.OrdinalIgnoreCase));

            if (!titleMatch && !procMatch)
                continue;

            if (PostMessageW(win.Handle, WM_CLOSE, 0, 0))
            {
                closedWindows++;
                matchedTitles.Add(win.Title);
            }
        }

        if (closedWindows > 0)
        {
            var label = matchedTitles.FirstOrDefault() ?? query;
            return (true, $"Sent WM_CLOSE to {closedWindows} window(s) for '{label}'.");
        }

        var closedProcs = 0;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (IsProtectedShellProcessName(proc.ProcessName))
                    continue;

                var procMatch = proc.ProcessName.Equals(queryStem, StringComparison.OrdinalIgnoreCase) ||
                                proc.ProcessName.Contains(queryStem, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrWhiteSpace(proc.MainWindowTitle) &&
                                 proc.MainWindowTitle.Contains(query, StringComparison.OrdinalIgnoreCase));

                if (!procMatch)
                    continue;

                if (force)
                {
                    proc.Kill(entireProcessTree: true);
                    closedProcs++;
                }
                else if (proc.MainWindowHandle != nint.Zero && proc.CloseMainWindow())
                {
                    closedProcs++;
                }
            }
            catch
            {
                // Skip inaccessible processes
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (closedProcs > 0)
            return (true, $"Closed {closedProcs} '{query}' process(es) safely.");

        return (false, $"No running non-shell window or process matching '{query}' was found.");
    }

    public static bool CaptureVirtualDesktopBmp(string outputPath)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0)
        {
            x = 0;
            y = 0;
            width = GetSystemMetrics(SM_CXSCREEN);
            height = GetSystemMetrics(SM_CYSCREEN);
        }

        return CaptureRegionBmp(outputPath, x, y, width, height);
    }

    public static bool CaptureRegionBmp(string outputPath, int x, int y, int width, int height)
    {
        if (!OperatingSystem.IsWindows() || width <= 0 || height <= 0)
            return false;

        var screenDc = GetDC(nint.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = CreateCompatibleBitmap(screenDc, width, height);
        var oldObj = SelectObject(memDc, hBitmap);

        try
        {
            BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY);
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = height,
                    biPlanes = 1,
                    biBitCount = 24,
                    biCompression = 0
                }
            };

            var stride = ((width * 3 + 3) / 4) * 4;
            var pixelBytes = new byte[stride * height];
            GetDIBits(memDc, hBitmap, 0, (uint)height, pixelBytes, ref bmi, 0);

            using var fs = File.Create(outputPath);
            using var bw = new BinaryWriter(fs);
            var fileSize = 14 + 40 + pixelBytes.Length;
            bw.Write((byte)'B');
            bw.Write((byte)'M');
            bw.Write(fileSize);
            bw.Write(0);
            bw.Write(54);

            bw.Write(40);
            bw.Write(width);
            bw.Write(height);
            bw.Write((ushort)1);
            bw.Write((ushort)24);
            bw.Write(0);
            bw.Write(pixelBytes.Length);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
            bw.Write(0);
            bw.Write(pixelBytes);
            return true;
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(nint.Zero, screenDc);
        }
    }

    public static bool CaptureVirtualDesktopPng(string outputPath)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0)
        {
            x = 0;
            y = 0;
            width = GetSystemMetrics(SM_CXSCREEN);
            height = GetSystemMetrics(SM_CYSCREEN);
        }

        return CaptureRegionPng(outputPath, x, y, width, height);
    }

    public static bool CaptureRegionPng(string outputPath, int x, int y, int width, int height)
    {
        if (!OperatingSystem.IsWindows() || width <= 0 || height <= 0)
            return false;

        EnsurePerMonitorDpiAwareness();
        var screenDc = GetDC(nint.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = CreateCompatibleBitmap(screenDc, width, height);
        var oldObj = SelectObject(memDc, hBitmap);

        try
        {
            BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY);
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down scanlines
                    biPlanes = 1,
                    biBitCount = 24,
                    biCompression = 0
                }
            };

            var stride = ((width * 3 + 3) / 4) * 4;
            var pixelBytes = new byte[stride * height];
            GetDIBits(memDc, hBitmap, 0, (uint)height, pixelBytes, ref bmi, 0);

            Write24BitBgrAsPng(outputPath, width, height, pixelBytes, stride);
            return true;
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(nint.Zero, screenDc);
        }
    }

    internal static void Write24BitBgrAsPng(string outputPath, int width, int height, byte[] topDownBgrBytes, int stride)
    {
        var rowSize = 1 + width * 3;
        var raw = new byte[rowSize * height];
        for (var row = 0; row < height; row++)
        {
            var dstRow = row * rowSize;
            var srcRow = row * stride;
            raw[dstRow] = 0; // Filter type: None
            for (var col = 0; col < width; col++)
            {
                var srcIdx = srcRow + col * 3;
                var dstIdx = dstRow + 1 + col * 3;
                raw[dstIdx] = topDownBgrBytes[srcIdx + 2];     // R
                raw[dstIdx + 1] = topDownBgrBytes[srcIdx + 1]; // G
                raw[dstIdx + 2] = topDownBgrBytes[srcIdx];     // B
            }
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = ms.ToArray();
        }

        using var fs = File.Create(outputPath);
        Span<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        fs.Write(signature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;  // Bit depth
        ihdr[9] = 2;  // Color type: RGB
        ihdr[10] = 0; // Compression
        ihdr[11] = 0; // Filter
        ihdr[12] = 0; // Interlace
        WritePngChunk(fs, "IHDR"u8, ihdr);
        WritePngChunk(fs, "IDAT"u8, compressed);
        WritePngChunk(fs, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBuf, data.Length);
        stream.Write(lenBuf);
        stream.Write(type);
        if (!data.IsEmpty)
            stream.Write(data);

        var crc = ComputeCrc32(type, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        stream.Write(crcBuf);
    }

    private static readonly uint[] Crc32Table = CreateCrc32Table();

    private static uint[] CreateCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in type)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (var b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    public static bool EnsureForegroundWindow(nint hWnd, int timeoutMs = 450)
    {
        if (!OperatingSystem.IsWindows() || hWnd == nint.Zero)
            return false;

        if (IsIconic(hWnd))
            ShowWindow(hWnd, SW_RESTORE);

        GetWindowThreadProcessId(hWnd, out var targetPid);

        bool IsTargetFocused()
        {
            var fg = GetForegroundWindow();
            if (fg == hWnd)
                return true;
            if (fg == nint.Zero || targetPid == 0)
                return false;
            GetWindowThreadProcessId(fg, out var fgPid);
            return fgPid == targetPid;
        }

        if (IsTargetFocused())
            return true;

        SetForegroundWindow(hWnd);
        BringWindowToTop(hWnd);

        if (!IsTargetFocused())
        {
            var fg = GetForegroundWindow();
            var fgThread = fg != nint.Zero ? GetWindowThreadProcessId(fg, out _) : 0u;
            var curThread = GetCurrentThreadId();
            var attached = false;
            try
            {
                if (fgThread != 0 && fgThread != curThread)
                    attached = AttachThreadInput(curThread, fgThread, true);
                SetForegroundWindow(hWnd);
                BringWindowToTop(hWnd);
            }
            finally
            {
                if (attached)
                    AttachThreadInput(curThread, fgThread, false);
            }
        }

        var deadline = Environment.TickCount64 + Math.Max(50, timeoutMs);
        while (!IsTargetFocused() && Environment.TickCount64 < deadline)
            Thread.Sleep(30);

        var ok = IsTargetFocused();
        if (ok)
            Thread.Sleep(60);
        return ok;
    }

    public static void SendMediaKey(ushort vk) => SendHotkey([vk]);

    public static string? GetClipboardText()
    {
        if (!OperatingSystem.IsWindows() || !OpenClipboard(nint.Zero))
            return null;
        try
        {
            const uint CF_UNICODETEXT = 13;
            var hData = GetClipboardData(CF_UNICODETEXT);
            if (hData == nint.Zero)
                return string.Empty;
            var ptr = GlobalLock(hData);
            if (ptr == nint.Zero)
                return string.Empty;
            try
            {
                return Marshal.PtrToStringUni(ptr) ?? string.Empty;
            }
            finally
            {
                GlobalUnlock(hData);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static bool SetClipboardText(string text)
    {
        if (!OperatingSystem.IsWindows() || !OpenClipboard(nint.Zero))
            return false;
        try
        {
            const uint CF_UNICODETEXT = 13;
            const uint GMEM_MOVEABLE = 0x0002;
            EmptyClipboard();
            var bytes = Encoding.Unicode.GetBytes(text + " ");
            var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (nuint)bytes.Length);
            if (hGlobal == nint.Zero)
                return false;
            var ptr = GlobalLock(hGlobal);
            if (ptr == nint.Zero)
                return false;
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }
            return SetClipboardData(CF_UNICODETEXT, hGlobal) != nint.Zero;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static RECT NormalizeWindowRect(int dwmHr, RECT dwmRect, RECT fallbackRect) =>
        dwmHr == 0 && dwmRect.Right > dwmRect.Left && dwmRect.Bottom > dwmRect.Top
            ? dwmRect
            : fallbackRect;

    public static RECT GetAccurateWindowRect(nint hWnd)
    {
        GetWindowRect(hWnd, out var fallback);
        if (!OperatingSystem.IsWindows())
            return fallback;
        try
        {
            var hr = DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var dwmRect, Marshal.SizeOf<RECT>());
            return NormalizeWindowRect(hr, dwmRect, fallback);
        }
        catch
        {
            return fallback;
        }
    }
}
