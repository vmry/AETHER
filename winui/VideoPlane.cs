using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Graphics;

namespace AETHER;

// The engine owns presentation, the UI owns the parent window. A region on
// our child HWND lets the real WinUI visual tree receive both composition
// and input inside each opaque control. No texture copies or extra windows.
internal sealed class VideoPlane : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint param);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("gdi32.dll")] static extern nint CreateRectRgn(int x, int y, int r, int b);
    [DllImport("gdi32.dll")] static extern nint CreateRoundRectRgn(int x, int y, int r, int b, int rx, int ry);
    [DllImport("gdi32.dll")] static extern int CombineRgn(nint dst, nint a, nint b, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint handle);

    readonly FrameworkElement slot;
    internal nint Handle { get; private set; }
    RectInt32 frame;
    internal RectInt32 Bounds => frame;
    internal bool Shown { get; private set; }
    internal VideoPlane(nint parent, FrameworkElement target)
    {
        slot = target;
        Handle = CreateWindowExW(0, "static", "", 0x4E000004, 0, 0, 1, 1, parent, 0, 0, 0);
        if (Handle == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    internal readonly record struct Cut(FrameworkElement? Element, double Radius = 0);
    List<RectInt32> previous = [];
    internal void Arrange(bool visible, params Cut[] panels)
    {
        if (Handle == 0 || slot.XamlRoot == null) return;
        var scale = slot.XamlRoot.RasterizationScale;
        int Px(double value) => (int)Math.Round(value * scale);
        var origin = slot.TransformToVisual(null).TransformPoint(new Point());
        var next = new RectInt32(Px(origin.X), Px(origin.Y), Px(slot.ActualWidth), Px(slot.ActualHeight));
        if (!visible || next.Width < 2 || next.Height < 2)
        {
            if (Shown) SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x97);
            Shown = false; return;
        }
        bool resize = !Shown || !next.Equals(frame);
        frame = next;
        List<RectInt32> cuts = [];
        foreach (var panel in panels)
        {
            var control = panel.Element;
            if (control is not { Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 } || control.XamlRoot == null)
            { cuts.Add(default); continue; }
            var p = control.TransformToVisual(slot).TransformPoint(new Point());
            cuts.Add(new RectInt32(Px(p.X), Px(p.Y), Px(control.ActualWidth), Px(control.ActualHeight)));
        }
        if (!resize && previous.SequenceEqual(cuts)) return;
        var mask = CreateRectRgn(0, 0, frame.Width, frame.Height);
        try
        {
            for (int i = 0; i < cuts.Count; i++)
            {
                var c = cuts[i];
                if (c.Width < 1 || c.Height < 1) continue;
                int radius = Px(2 * panels[i].Radius);
                var rect = radius > 0 ? CreateRoundRectRgn(c.X, c.Y, c.X + c.Width + 1, c.Y + c.Height + 1, radius, radius)
                    : CreateRectRgn(c.X, c.Y, c.X + c.Width, c.Y + c.Height);
                try { if (CombineRgn(mask, mask, rect, 4) == 0) throw new InvalidOperationException("clip"); }
                finally { DeleteObject(rect); }
            }
            if (SetWindowRgn(Handle, mask, true) == 0) throw new InvalidOperationException("region");
            mask = 0; // success transfers ownership to Windows
            previous = cuts;
        }
        finally { if (mask != 0) DeleteObject(mask); }
        if (resize) SetWindowPos(Handle, 0, frame.X, frame.Y, frame.Width, frame.Height, 0x50);
        Shown = true;
    }
    public void Dispose()
    {
        if (Handle != 0) { DestroyWindow(Handle); Handle = 0; }
    }
}
