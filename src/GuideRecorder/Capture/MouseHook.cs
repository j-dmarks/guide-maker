using System.Runtime.InteropServices;

namespace GuideRecorder.Capture;

public enum ClickButton { Left, Right, Middle }

/// <summary>
/// System-wide low-level mouse hook. Must be installed from a thread with a message loop
/// (the WPF UI thread). Handlers run on that thread and must return quickly.
/// </summary>
public sealed class MouseHook : IDisposable
{
    private readonly Native.LowLevelMouseProc _proc; // keep a reference so the GC doesn't collect it
    private IntPtr _hook;

    public event Action<ClickButton, int, int>? MouseDown;

    public MouseHook() => _proc = HookCallback;

    public bool IsInstalled => _hook != IntPtr.Zero;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException($"Could not install mouse hook (error {Marshal.GetLastWin32Error()}).");
    }

    public void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            ClickButton? button = msg switch
            {
                Native.WM_LBUTTONDOWN => ClickButton.Left,
                Native.WM_RBUTTONDOWN => ClickButton.Right,
                Native.WM_MBUTTONDOWN => ClickButton.Middle,
                _ => null
            };
            if (button is not null)
            {
                var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                try { MouseDown?.Invoke(button.Value, data.pt.X, data.pt.Y); }
                catch { /* never let an exception escape into the hook chain */ }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();
}
