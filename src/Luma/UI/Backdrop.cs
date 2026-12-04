using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace Luma.UI;

/// <summary>
/// Window surface for Luma's app windows: dark title-bar mode, rounded corners, and Luma's own
/// graphite backdrop with a faint icy glow. The system Mica fallback rendered as flat grey when
/// the window was inactive, so Luma paints its own deterministic surface instead.
/// </summary>
public static class Backdrop
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    public enum Kind { Mica = 2, Acrylic = 3, Tabbed = 4 }

    /// <summary>Call from SourceInitialized. Returns false: Luma draws its own surface.</summary>
    public static bool Apply(Window window, Kind kind, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var on = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        var round = 2;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        return false;
    }

    public static System.Windows.Media.Brush WindowFill(bool backdropActive)
    {
        if (Theme.HighContrast) return Theme.Surface;
        var group = new DrawingGroup();
        var rect = new Rect(0, 0, 1, 1);
        var baseBrush = Theme.Light
            ? new LinearGradientBrush(Color.FromRgb(0xF7, 0xF9, 0xFC), Color.FromRgb(0xEC, 0xF1, 0xF6), new Point(0, 0), new Point(1, 1))
            : new LinearGradientBrush(Color.FromRgb(0x13, 0x18, 0x23), Color.FromRgb(0x0A, 0x0C, 0x12), new Point(0, 0), new Point(1, 1));
        group.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(rect)));
        var ice = new RadialGradientBrush { Center = new Point(0.08, 0.0), GradientOrigin = new Point(0.08, 0.0), RadiusX = 0.55, RadiusY = 0.7 };
        ice.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Theme.Light ? 0x30 : 0x26), 0x8A, 0xDA, 0xFF), 0));
        ice.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0x8A, 0xDA, 0xFF), 1));
        group.Children.Add(new GeometryDrawing(ice, null, new RectangleGeometry(rect)));
        var ghost = new RadialGradientBrush { Center = new Point(1.0, 1.0), GradientOrigin = new Point(1.0, 1.0), RadiusX = 0.6, RadiusY = 0.6 };
        ghost.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Theme.Light ? 0x1C : 0x16), 0xC3, 0xB4, 0xFF), 0));
        ghost.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xC3, 0xB4, 0xFF), 1));
        group.Children.Add(new GeometryDrawing(ghost, null, new RectangleGeometry(rect)));
        var brush = new DrawingBrush(group) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }
}
