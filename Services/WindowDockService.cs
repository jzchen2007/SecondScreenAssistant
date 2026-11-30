using System.Text;
using SecondScreenAssistant.Interop;

namespace SecondScreenAssistant.Services;

public sealed class WindowDockService : IDisposable
{
    private IntPtr _assistantHwnd;
    private IntPtr _moveStartHook;
    private IntPtr _moveEndHook;
    private IntPtr _locationHook;
    private IntPtr _destroyHook;

    // 必须持有委托引用防止被 GC 回收
    private readonly NativeMethods.WinEventDelegate _winEventProc;

    private IntPtr _draggingHwnd;
    private bool _isHoveringDropZone;

    private IntPtr _dockedHwnd;
    private NativeMethods.RECT _originalRect;
    private IntPtr _originalStyle;
    private bool _isBorderless = true;
    private bool _isCollapsed;
    private NativeMethods.RECT _targetDockRect;

    public IntPtr DockedHwnd => _dockedHwnd;
    public bool HasDockedWindow => _dockedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_dockedHwnd);
    public bool IsBorderless => _isBorderless;

    public event Action<bool>? DragHoverChanged;
    public event Action<string>? WindowDocked;
    public event Action? WindowReleased;

    public WindowDockService()
    {
        _winEventProc = OnWinEvent;
    }

    public void Initialize(IntPtr assistantHwnd)
    {
        _assistantHwnd = assistantHwnd;

        uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
        _moveStartHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZESTART,
            NativeMethods.EVENT_SYSTEM_MOVESIZESTART,
            IntPtr.Zero, _winEventProc, 0, 0, flags);

        _moveEndHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
            IntPtr.Zero, _winEventProc, 0, 0, flags);

        _locationHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero, _winEventProc, 0, 0, flags);

        _destroyHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_DESTROY,
            NativeMethods.EVENT_OBJECT_DESTROY,
            IntPtr.Zero, _winEventProc, 0, 0, flags);
    }

    public void UpdateTargetRect(NativeMethods.RECT screenRect)
    {
        _targetDockRect = screenRect;
        if (HasDockedWindow && !_isCollapsed)
        {
            PositionDockedWindow();
        }
    }

    public void SetCollapsed(bool collapsed)
    {
        _isCollapsed = collapsed;
        if (!HasDockedWindow) return;

        if (collapsed)
        {
            NativeMethods.ShowWindow(_dockedHwnd, NativeMethods.SW_MINIMIZE);
        }
        else
        {
            NativeMethods.ShowWindow(_dockedHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            PositionDockedWindow();
        }
    }

    public void ToggleBorderless(bool borderless)
    {
        _isBorderless = borderless;
        if (!HasDockedWindow) return;

        ApplyBorderStyle(_dockedHwnd, borderless);
        if (!_isCollapsed)
        {
            PositionDockedWindow();
        }
    }

    public void DockWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == _assistantHwnd || !NativeMethods.IsWindow(hwnd))
            return;

        if (HasDockedWindow && _dockedHwnd != hwnd)
        {
            ReleaseWindow();
        }

        NativeMethods.GetWindowRect(hwnd, out _originalRect);
        _originalStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        _dockedHwnd = hwnd;
        _isCollapsed = false;

        ApplyBorderStyle(hwnd, _isBorderless);
        PositionDockedWindow();

        string title = GetWindowTitle(hwnd);
        WindowDocked?.Invoke(string.IsNullOrWhiteSpace(title) ? "外部媒体窗口" : title);
    }

    public void ReleaseWindow()
    {
        if (_dockedHwnd == IntPtr.Zero) return;

        IntPtr hwnd = _dockedHwnd;
        _dockedHwnd = IntPtr.Zero;

        if (NativeMethods.IsWindow(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, _originalStyle);
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_NOTOPMOST,
                _originalRect.Left,
                _originalRect.Top,
                Math.Max(400, _originalRect.Width),
                Math.Max(300, _originalRect.Height),
                NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        WindowReleased?.Invoke();
    }

    private void PositionDockedWindow()
    {
        if (!HasDockedWindow || _targetDockRect.Width <= 0 || _targetDockRect.Height <= 0)
            return;

        NativeMethods.SetWindowPos(
            _dockedHwnd,
            NativeMethods.HWND_TOPMOST,
            _targetDockRect.Left,
            _targetDockRect.Top,
            _targetDockRect.Width,
            _targetDockRect.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
    }

    private static void ApplyBorderStyle(IntPtr hwnd, bool borderless)
    {
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE).ToInt64();
        if (borderless)
        {
            style &= ~(NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME |
                       NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX | NativeMethods.WS_SYSMENU);
        }
        else
        {
            style |= NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME | NativeMethods.WS_SYSMENU;
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, new IntPtr(style));

        int cornerPref = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || hwnd == _assistantHwnd)
            return;

        switch (eventType)
        {
            case NativeMethods.EVENT_SYSTEM_MOVESIZESTART:
                if (NativeMethods.IsWindowVisible(hwnd))
                {
                    _draggingHwnd = hwnd;
                }
                break;

            case NativeMethods.EVENT_OBJECT_LOCATIONCHANGE:
                if (_draggingHwnd == hwnd && NativeMethods.GetCursorPos(out var pt))
                {
                    bool inside = IsPointInRect(pt, _targetDockRect);
                    if (inside != _isHoveringDropZone)
                    {
                        _isHoveringDropZone = inside;
                        DragHoverChanged?.Invoke(inside);
                    }
                }
                break;

            case NativeMethods.EVENT_SYSTEM_MOVESIZEEND:
                if (_draggingHwnd == hwnd)
                {
                    bool shouldDock = _isHoveringDropZone ||
                        (NativeMethods.GetCursorPos(out var ptEnd) && IsPointInRect(ptEnd, _targetDockRect));

                    _draggingHwnd = IntPtr.Zero;
                    if (_isHoveringDropZone)
                    {
                        _isHoveringDropZone = false;
                        DragHoverChanged?.Invoke(false);
                    }

                    if (shouldDock)
                    {
                        DockWindow(hwnd);
                    }
                }
                break;

            case NativeMethods.EVENT_OBJECT_DESTROY:
                if (hwnd == _dockedHwnd)
                {
                    _dockedHwnd = IntPtr.Zero;
                    WindowReleased?.Invoke();
                }
                break;
        }
    }

    private static bool IsPointInRect(NativeMethods.POINT pt, NativeMethods.RECT rect)
    {
        // 放宽一点顶部识别热区，即使媒体框处于收起状态也容易拖入
        int bottom = Math.Max(rect.Bottom, rect.Top + 140);
        return pt.X >= rect.Left && pt.X <= rect.Right && pt.Y >= rect.Top && pt.Y <= bottom;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public void Dispose()
    {
        ReleaseWindow();
        if (_moveStartHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_moveStartHook);
        if (_moveEndHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_moveEndHook);
        if (_locationHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_locationHook);
        if (_destroyHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_destroyHook);
    }
}
