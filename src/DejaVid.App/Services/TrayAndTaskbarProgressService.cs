using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace DejaVid.App.Services;

public enum TrayScanVisualState
{
    Idle = 0,
    Indeterminate = 1,
    Running = 2,
    Paused = 3
}

/// <summary>
/// Displays a live scanning loading indicator in both:
/// 1. The Windows Taskbar icon (native ITaskbarList3 green/yellow progress bar).
/// 2. The Windows System Tray / Notification Area (animated brand-colored loading ring + live % tooltip; click to restore window).
/// </summary>
public sealed class TrayAndTaskbarProgressService : IDisposable
{
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 42;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const int SW_RESTORE = 9;
    private const uint TrayIconId = 1001;
    private const nuint SubclassId = 0x44564944; // "DVID"

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const int SpinnerFrameCount = 8;

    private enum TaskbarProgressState
    {
        NoProgress = 0x0,
        Indeterminate = 0x1,
        Normal = 0x2,
        Error = 0x4,
        Paused = 0x8
    }

    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _spinnerTimer;
    private readonly ITaskbarList3? _taskbarList;
    private readonly nint[] _spinnerFrames;
    private readonly nint _pausedIcon;
    private readonly SubclassProc _subclassProc; // Kept rooted to prevent GC collection while subclassed

    private bool _subclassInstalled;
    private bool _trayVisible;
    private bool _disposed;
    private int _frameIndex;
    private TrayScanVisualState _state = TrayScanVisualState.Idle;
    private string _tooltip = "DejaVid";

    public TrayAndTaskbarProgressService(nint hwnd, DispatcherQueue dispatcherQueue)
    {
        _hwnd = hwnd;

        try
        {
            _taskbarList = (ITaskbarList3)new TaskbarListCom();
            _taskbarList.HrInit();
        }
        catch
        {
            _taskbarList = null;
        }

        _spinnerFrames = new nint[SpinnerFrameCount];
        for (var i = 0; i < SpinnerFrameCount; i++)
        {
            _spinnerFrames[i] = CreateSpinnerIconHandle(i, SpinnerFrameCount, paused: false);
        }
        _pausedIcon = CreateSpinnerIconHandle(0, SpinnerFrameCount, paused: true);

        _subclassProc = WindowSubclassCallback;
        _subclassInstalled = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);

        _spinnerTimer = dispatcherQueue.CreateTimer();
        _spinnerTimer.Interval = TimeSpan.FromMilliseconds(160);
        _spinnerTimer.IsRepeating = true;
        _spinnerTimer.Tick += (_, _) => OnSpinnerTick();
    }

    public void UpdateProgress(TrayScanVisualState state, double percent, string? tooltipDetail = null)
    {
        if (_disposed) return;

        _state = state;
        var clampedPct = Math.Clamp(percent, 0, 100);

        if (state == TrayScanVisualState.Idle)
        {
            _spinnerTimer.Stop();
            SetTaskbarState(TaskbarProgressState.NoProgress, 0, 100);
            HideTrayIcon();
            return;
        }

        _tooltip = BuildTooltip(state, clampedPct, tooltipDetail);

        switch (state)
        {
            case TrayScanVisualState.Indeterminate:
                SetTaskbarState(TaskbarProgressState.Indeterminate, 0, 100);
                EnsureTrayIcon(_spinnerFrames[_frameIndex], _tooltip);
                if (!_spinnerTimer.IsRunning) _spinnerTimer.Start();
                break;

            case TrayScanVisualState.Running:
                SetTaskbarState(TaskbarProgressState.Normal, (ulong)Math.Round(clampedPct * 10), 1000);
                EnsureTrayIcon(_spinnerFrames[_frameIndex], _tooltip);
                if (!_spinnerTimer.IsRunning) _spinnerTimer.Start();
                break;

            case TrayScanVisualState.Paused:
                _spinnerTimer.Stop();
                SetTaskbarState(TaskbarProgressState.Paused, (ulong)Math.Round(clampedPct * 10), 1000);
                EnsureTrayIcon(_pausedIcon, _tooltip);
                break;
        }
    }

    private void OnSpinnerTick()
    {
        if (_disposed || !_trayVisible || (_state != TrayScanVisualState.Running && _state != TrayScanVisualState.Indeterminate))
        {
            _spinnerTimer.Stop();
            return;
        }

        _frameIndex = (_frameIndex + 1) % SpinnerFrameCount;
        EnsureTrayIcon(_spinnerFrames[_frameIndex], _tooltip);
    }

    private void SetTaskbarState(TaskbarProgressState state, ulong completed, ulong total)
    {
        if (_taskbarList is null) return;
        try
        {
            _taskbarList.SetProgressState(_hwnd, state);
            if (state is TaskbarProgressState.Normal or TaskbarProgressState.Paused)
            {
                _taskbarList.SetProgressValue(_hwnd, completed, total);
            }
        }
        catch
        {
            // Ignore shell taskbar errors if Explorer is restarting
        }
    }

    private void EnsureTrayIcon(nint hIcon, string tip)
    {
        if (hIcon == nint.Zero) return;

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = hIcon,
            szTip = tip.Length > 127 ? tip[..127] : tip
        };

        if (!_trayVisible)
        {
            if (Shell_NotifyIconW(NIM_ADD, ref data))
            {
                _trayVisible = true;
            }
        }
        else
        {
            Shell_NotifyIconW(NIM_MODIFY, ref data);
        }
    }

    private void HideTrayIcon()
    {
        if (!_trayVisible) return;

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId
        };
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _trayVisible = false;
    }

    private nint WindowSubclassCallback(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_TRAYICON)
        {
            var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WM_LBUTTONUP or WM_LBUTTONDBLCLK or WM_RBUTTONUP)
            {
                ShowWindow(_hwnd, SW_RESTORE);
                SetForegroundWindow(_hwnd);
            }
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static string BuildTooltip(TrayScanVisualState state, double pct, string? detail)
    {
        var prefix = state switch
        {
            TrayScanVisualState.Indeterminate => "DejaVid — Scanning...",
            TrayScanVisualState.Paused => $"DejaVid — Paused ({pct:0}%)",
            TrayScanVisualState.Running => $"DejaVid — Scanning {pct:0}%",
            _ => "DejaVid"
        };

        return string.IsNullOrWhiteSpace(detail) ? prefix : $"{prefix} • {detail}";
    }

    /// <summary>
    /// Renders a crisp 32x32 ARGB loading ring HICON in DejaVid's brand palette (plum -> coral -> gold)
    /// without requiring System.Drawing or external libraries.
    /// </summary>
    private static nint CreateSpinnerIconHandle(int frame, int totalFrames, bool paused)
    {
        const int size = 32;
        var pixels = new byte[size * size * 4]; // BGRA
        const double center = (size - 1) / 2.0;
        const double outerR = 14.5;
        const double innerR = 8.5;
        var headAngle = (frame / (double)totalFrames) * Math.PI * 2.0 - Math.PI / 2.0;

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = x - center;
                var dy = y - center;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                var idx = (y * size + x) * 4;

                // Crisp play/pause symbol in center
                if (!paused && dist < innerR - 1.5)
                {
                    // Small centered white play triangle
                    var px = dx + 1.5;
                    if (px >= -2.5 && px <= 4.5 && Math.Abs(dy) <= (4.5 - px) * 0.62)
                    {
                        pixels[idx + 0] = 255;
                        pixels[idx + 1] = 255;
                        pixels[idx + 2] = 255;
                        pixels[idx + 3] = 235;
                    }
                    continue;
                }

                if (paused && dist < innerR - 1.5)
                {
                    // Two crisp vertical pause bars
                    if (Math.Abs(dy) <= 3.5 && ((dx >= -3.5 && dx <= -1.2) || (dx >= 1.2 && dx <= 3.5)))
                    {
                        pixels[idx + 0] = 75;  // B
                        pixels[idx + 1] = 200; // G
                        pixels[idx + 2] = 250; // R (warm amber/gold)
                        pixels[idx + 3] = 255;
                    }
                    continue;
                }

                // Ring alpha with 1px anti-aliasing
                var outerEdge = Math.Clamp(outerR - dist + 0.5, 0, 1);
                var innerEdge = Math.Clamp(dist - innerR + 0.5, 0, 1);
                var ringAlpha = outerEdge * innerEdge;
                if (ringAlpha <= 0.01) continue;

                if (paused)
                {
                    pixels[idx + 0] = 75;
                    pixels[idx + 1] = 200;
                    pixels[idx + 2] = 250;
                    pixels[idx + 3] = (byte)(ringAlpha * 245);
                    continue;
                }

                // Angular distance behind rotating head (0 = head, 1 = tail)
                var angle = Math.Atan2(dy, dx);
                var diff = (headAngle - angle) % (Math.PI * 2.0);
                if (diff < 0) diff += Math.PI * 2.0;
                var trail = diff / (Math.PI * 2.0); // 0..1

                // Bright arc over the leading 70%, subtle track over remaining 30%
                var intensity = trail < 0.72 ? 1.0 - (trail / 0.72) * 0.78 : 0.16;

                // DejaVid brand gradient: gold (#F8C95B) at head -> coral (#EC5C49) -> plum (#9C2579)
                byte r, g, b;
                if (trail < 0.35)
                {
                    var t = trail / 0.35;
                    r = (byte)(248 + (236 - 248) * t);
                    g = (byte)(201 + (92 - 201) * t);
                    b = (byte)(91 + (73 - 91) * t);
                }
                else
                {
                    var t = Math.Min(1.0, (trail - 0.35) / 0.50);
                    r = (byte)(236 + (156 - 236) * t);
                    g = (byte)(92 + (37 - 92) * t);
                    b = (byte)(73 + (121 - 73) * t);
                }

                pixels[idx + 0] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = (byte)(ringAlpha * intensity * 255);
            }
        }

        var hColor = CreateBitmap(size, size, 1, 32, pixels);
        var hMask = CreateBitmap(size, size, 1, 1, new byte[(size * size) / 8]);
        if (hColor == nint.Zero || hMask == nint.Zero)
        {
            if (hColor != nint.Zero) DeleteObject(hColor);
            if (hMask != nint.Zero) DeleteObject(hMask);
            return nint.Zero;
        }

        try
        {
            var info = new ICONINFO
            {
                fIcon = true,
                hbmColor = hColor,
                hbmMask = hMask
            };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            DeleteObject(hColor);
            DeleteObject(hMask);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _spinnerTimer.Stop();
        SetTaskbarState(TaskbarProgressState.NoProgress, 0, 100);
        HideTrayIcon();

        if (_subclassInstalled)
        {
            RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _subclassInstalled = false;
        }

        foreach (var h in _spinnerFrames)
        {
            if (h != nint.Zero) DestroyIcon(h);
        }
        if (_pausedIcon != nint.Zero) DestroyIcon(_pausedIcon);

        if (_taskbarList is not null)
        {
            Marshal.ReleaseComObject(_taskbarList);
        }
    }

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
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
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarListCom
    {
    }

    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);

        // ITaskbarList2
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);

        // ITaskbarList3
        void SetProgressValue(nint hwnd, ulong ullCompleted, ulong ullTotal);
        void SetProgressState(nint hwnd, TaskbarProgressState tbpFlags);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("gdi32.dll")]
    private static extern nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    private static extern nint CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);
}
