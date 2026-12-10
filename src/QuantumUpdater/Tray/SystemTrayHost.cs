using System.ComponentModel;
using System.Runtime.InteropServices;

namespace QuantumUpdater.Tray;

/// <summary>
/// Native Win32 Shell_NotifyIconW system tray host for DeskVerve (49.2).
/// Uses a hidden message-only window to handle tray mouse callbacks and context menu commands.
/// </summary>
public sealed class SystemTrayHost : IDisposable
{
    private const uint WM_NULL = 0x0000;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 1;
    private const uint NIN_BALLOONUSERCLICK = 0x0405;

    private static readonly IntPtr HwndMessage = new(-3);

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;

    private const uint NIIF_INFO = 0x00000001;
    private const uint NIIF_ERROR = 0x00000003;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;
    private const int IDI_APPLICATION = 32512;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RIGHTALIGN = 0x0008;
    private const uint TPM_BOTTOMALIGN = 0x0020;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const uint CmdOpen = 1001;
    private const uint CmdCheckNow = 1002;
    private const uint CmdUpdateAll = 1003;
    private const uint CmdExit = 1004;

    private readonly object _gate = new();
    private readonly string _className = $"DeskVerveTray_{Guid.NewGuid():N}";
    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _hInstance;
    private readonly IntPtr _hIcon;
    private readonly bool _ownsIcon;
    private IntPtr _hwnd;
    private bool _iconAdded;
    private int _pendingCount;
    private bool _disposed;

    public SystemTrayHost()
    {
        _wndProc = WindowProc;
        _hInstance = GetModuleHandleW(null);
        (_hIcon, _ownsIcon) = LoadTrayIcon();

        try
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = _hInstance,
                hIcon = _hIcon,
                lpszClassName = _className,
            };

            if (RegisterClassExW(ref wc) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed for DeskVerve tray window.");
            }

            _hwnd = CreateWindowExW(
                0,
                _className,
                "DeskVerveTrayWindow",
                0,
                0,
                0,
                0,
                0,
                HwndMessage,
                IntPtr.Zero,
                _hInstance,
                IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                UnregisterClassW(_className, _hInstance);
                throw new Win32Exception(err, "CreateWindowExW failed for DeskVerve tray window.");
            }

            var nid = CreateBaseNotifyData();
            nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            nid.uCallbackMessage = WM_TRAYICON;
            nid.hIcon = _hIcon;
            nid.szTip = "DeskVerve";

            _iconAdded = Shell_NotifyIconW(NIM_ADD, ref nid);
        }
        catch
        {
            if (_ownsIcon && _hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
            }
            throw;
        }
    }

    public event Action? OpenRequested;
    public event Action? CheckNowRequested;
    public event Action? UpdateAllRequested;
    public event Action? ExitRequested;

    public void SetUpdateCount(int pendingCount)
    {
        int clamped = Math.Max(0, pendingCount);
        lock (_gate)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return;
            }

            _pendingCount = clamped;
            if (!_iconAdded)
            {
                return;
            }

            var nid = CreateBaseNotifyData();
            nid.uFlags = NIF_TIP;
            nid.szTip = Truncate(FormatTooltip(clamped), 127);
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }
    }

    public void ShowBalloon(string title, string message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _hwnd == IntPtr.Zero || !_iconAdded)
            {
                return;
            }

            var nid = CreateBaseNotifyData();
            nid.uFlags = NIF_INFO;
            nid.szInfoTitle = Truncate(title ?? "DeskVerve", 63);
            nid.szInfo = Truncate(message, 255);
            nid.dwInfoFlags = isError ? NIIF_ERROR : NIIF_INFO;
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }
    }

    private static string FormatTooltip(int count)
    {
        return count switch
        {
            <= 0 => "DeskVerve",
            1 => "DeskVerve \u2014 1 update available",
            _ => $"DeskVerve \u2014 {count} updates available",
        };
    }

    private NOTIFYICONDATAW CreateBaseNotifyData()
    {
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed)
        {
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case WM_TRAYICON:
            {
                uint trayEvent = unchecked((uint)(lParam.ToInt64() & 0xFFFF));
                if (trayEvent == WM_LBUTTONDBLCLK || trayEvent == NIN_BALLOONUSERCLICK)
                {
                    InvokeSafe(OpenRequested);
                }
                else if (trayEvent == WM_RBUTTONUP)
                {
                    ShowContextMenu();
                }
                return IntPtr.Zero;
            }

            case WM_COMMAND:
            {
                uint commandId = unchecked((uint)(wParam.ToInt64() & 0xFFFF));
                switch (commandId)
                {
                    case CmdOpen:
                        InvokeSafe(OpenRequested);
                        break;
                    case CmdCheckNow:
                        InvokeSafe(CheckNowRequested);
                        break;
                    case CmdUpdateAll:
                        InvokeSafe(UpdateAllRequested);
                        break;
                    case CmdExit:
                        InvokeSafe(ExitRequested);
                        break;
                }
                return IntPtr.Zero;
            }

            case WM_DESTROY:
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        int pendingCount;
        IntPtr hwnd;
        lock (_gate)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
            {
                return;
            }

            pendingCount = _pendingCount;
            hwnd = _hwnd;
        }

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenuW(menu, MF_STRING, new UIntPtr(CmdOpen), "Open DeskVerve");
            AppendMenuW(menu, MF_STRING, new UIntPtr(CmdCheckNow), "Check for updates now");
            if (pendingCount > 0)
            {
                AppendMenuW(menu, MF_STRING, new UIntPtr(CmdUpdateAll), "Update all available");
            }

            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, new UIntPtr(CmdExit), "Exit DeskVerve");

            if (!GetCursorPos(out var pt))
            {
                pt = default;
            }

            SetForegroundWindow(hwnd);
            TrackPopupMenuEx(
                menu,
                TPM_RIGHTALIGN | TPM_BOTTOMALIGN | TPM_RIGHTBUTTON,
                pt.X,
                pt.Y,
                hwnd,
                IntPtr.Zero);
            PostMessageW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void InvokeSafe(Action? handler)
    {
        try
        {
            handler?.Invoke();
        }
        catch
        {
            // Tray callbacks must never crash the Win32 message loop.
        }
    }

    private static (IntPtr Icon, bool OwnsIcon) LoadTrayIcon()
    {
        int cx = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        int cy = Math.Max(16, GetSystemMetrics(SM_CYSMICON));

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "desk-verve-icon.ico"),
            Path.Combine(AppContext.BaseDirectory, "brand", "desk-verve-icon.ico"),
        ];

        foreach (var path in candidates)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            IntPtr loaded = LoadImageW(IntPtr.Zero, path, IMAGE_ICON, cx, cy, LR_LOADFROMFILE | LR_DEFAULTSIZE);
            if (loaded != IntPtr.Zero)
            {
                return (loaded, true);
            }
        }

        IntPtr fallback = LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
        return (fallback, false);
    }

    private static string Truncate(string value, int maxChars)
    {
        return value.Length <= maxChars ? value : value[..maxChars];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_hwnd != IntPtr.Zero)
            {
                if (_iconAdded)
                {
                    var nid = CreateBaseNotifyData();
                    Shell_NotifyIconW(NIM_DELETE, ref nid);
                    _iconAdded = false;
                }

                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
                UnregisterClassW(_className, _hInstance);
            }

            if (_ownsIcon && _hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst,
        string name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackPopupMenuEx(
        IntPtr hMenu,
        uint uFlags,
        int x,
        int y,
        IntPtr hwnd,
        IntPtr lptpm);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
