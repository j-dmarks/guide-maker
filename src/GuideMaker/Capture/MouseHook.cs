using System.Runtime.InteropServices;

namespace GuideMaker.Capture;

public enum ClickButton { Left, Right, Middle }

/// <summary>A mouse button press as the hook saw it.</summary>
/// <param name="Time">When Windows says it happened (milliseconds, wraps like GetTickCount), which can be
/// earlier than when the hook gets it if the hook was busy.</param>
/// <param name="Injected">Sent by software (SendInput and the like) rather than by the mouse itself.</param>
public readonly record struct MousePress(ClickButton Button, int X, int Y, uint Time, bool Injected);

/// <summary>
/// System-wide low-level mouse hook. Must be installed from a thread with a message loop
/// (the WPF UI thread). Handlers run on that thread and must return quickly.
/// </summary>
public sealed class MouseHook : IDisposable
{
    private readonly Native.LowLevelMouseProc _proc; // keep a reference so the GC doesn't collect it
    private IntPtr _hook;

    public event Action<MousePress>? MouseDown;
    public event Action<ClickButton>? MouseUp;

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
            try
            {
                switch (wParam.ToInt32())
                {
                    case Native.WM_LBUTTONDOWN: Down(ClickButton.Left, lParam); break;
                    case Native.WM_RBUTTONDOWN: Down(ClickButton.Right, lParam); break;
                    case Native.WM_MBUTTONDOWN: Down(ClickButton.Middle, lParam); break;
                    case Native.WM_LBUTTONUP: MouseUp?.Invoke(ClickButton.Left); break;
                    case Native.WM_RBUTTONUP: MouseUp?.Invoke(ClickButton.Right); break;
                    case Native.WM_MBUTTONUP: MouseUp?.Invoke(ClickButton.Middle); break;
                }
            }
            catch { /* never let an exception escape into the hook chain */ }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void Down(ClickButton button, IntPtr lParam)
    {
        var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
        bool injected = (data.flags & (Native.LLMHF_INJECTED | Native.LLMHF_LOWER_IL_INJECTED)) != 0;
        MouseDown?.Invoke(new MousePress(button, data.pt.X, data.pt.Y, data.time, injected));
    }

    public void Dispose() => Uninstall();
}
