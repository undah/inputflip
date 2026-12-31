using System.Runtime.InteropServices;

namespace InputFlip.Native;

/// <summary>
/// Tells when you start and stop dragging a window or one of its edges, with the mouse or the keyboard. From Windows'
/// own messages: AppWindow only reports sizes, not who changed them.
/// </summary>
internal sealed class DragWatcher
{
    private const uint WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232, WM_NCDESTROY = 0x0082;

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    private readonly SubclassProc _proc; // kept alive as long as the window
    private readonly Action _started, _ended;

    public DragWatcher(IntPtr hwnd, Action started, Action ended)
    {
        (_started, _ended) = (started, ended);
        _proc = OnMessage;
        if (!SetWindowSubclass(hwnd, _proc, 1, 0)) InputFlip.Core.Log.Warn("Watching the window's size failed; a size you drag it to won't be remembered.");
    }

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (message == WM_ENTERSIZEMOVE) _started();
        var result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (message == WM_EXITSIZEMOVE) _ended();
        else if (message == WM_NCDESTROY) RemoveWindowSubclass(hwnd, _proc, 1);
        return result;
    }

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
