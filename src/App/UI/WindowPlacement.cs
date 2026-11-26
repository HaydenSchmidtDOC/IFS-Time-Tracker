using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TimeTracker.App.UI;

/// <summary>Positions a window in physical pixels with SetWindowPos. WPF's Left/Top are DIPs of
/// whichever monitor the window starts on, which lands it in the wrong place across mixed DPI.</summary>
public static class WindowPlacement
{
    /// <summary>Centre the window on a physical point, kept inside that monitor's work area.</summary>
    public static void CentreOn(Window w, Drawing.Point centre, Size dipSize)
    {
        var (pw, ph) = ToPixels(w, dipSize);
        Move(w, centre.X - pw / 2, centre.Y - ph / 2, pw, ph, Forms.Screen.FromPoint(centre).WorkingArea);
    }

    /// <summary>Above the anchor if it fits, otherwise below; right edges aligned; inside the work area.</summary>
    public static void Near(Window w, Drawing.Rectangle anchor, Size dipSize)
    {
        var (pw, ph) = ToPixels(w, dipSize);
        var wa = Forms.Screen.FromRectangle(anchor).WorkingArea;
        int y = anchor.Top - ph >= wa.Top ? anchor.Top - ph : anchor.Bottom;
        Move(w, anchor.Right - pw, y, pw, ph, wa);
    }

    /// <summary>The window's rectangle in physical pixels.</summary>
    public static Drawing.Rectangle Bounds(Window w)
    {
        GetWindowRect(new WindowInteropHelper(w).Handle, out var r);
        return Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private static (int, int) ToPixels(Window w, Size dip)
    {
        var dpi = VisualTreeHelper.GetDpi(w);
        return ((int)Math.Round(dip.Width * dpi.DpiScaleX), (int)Math.Round(dip.Height * dpi.DpiScaleY));
    }

    private static void Move(Window w, int x, int y, int pw, int ph, Drawing.Rectangle wa)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        x = Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - pw));
        y = Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - ph));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
