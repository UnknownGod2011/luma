using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Windows.Point;

namespace Luma.Effects;

internal static class HauntArt
{
    internal static BitmapSource Load(string name)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri("pack://application:,,,/Luma;component/Assets/Haunt/" + name);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }
    internal static readonly Brush Light = Freeze(new RadialGradientBrush
    {
        GradientStops = {
            new(Color.FromArgb(210, 198, 244, 255), 0),
            new(Color.FromArgb(115, 67, 186, 255), .15),
            new(Color.FromArgb(39, 34, 105, 255), .43),
            new(Color.FromArgb(0, 31, 68, 196), 1) }
    });
}

public sealed class HauntBack : FrameworkElement
{
    private static readonly Lazy<Brush> Clearing = new(() => HauntArt.Freeze(new ImageBrush(HauntArt.Load("clearing.jpg")) { Stretch = Stretch.UniformToFill }));
    private readonly HauntSim _sim;
    public HauntBack(HauntSim sim) { _sim = sim; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        var s = _sim;
        if (s.Anchor.IsEmpty || s.Anchor.Width <= 0) return;
        var foot = new Point(s.Anchor.X + s.Anchor.Width * .5, s.Anchor.Bottom - s.Anchor.Height * .025);
        if (s.Home && s.Scene > 0)
        {
            dc.PushOpacity(s.Scene);
            dc.DrawRectangle(Clearing.Value, null, new Rect(s.Bounds));
            if (s.Draining && s.Energy > 0)
            {
                dc.PushOpacity(.18 + .46 * s.Energy / 100);
                dc.DrawEllipse(HauntArt.Light, null, foot, s.Anchor.Width * .51, s.Anchor.Height * .068);
                dc.Pop();
            }
            dc.Pop();
        }
        if (s.Study > 0)
        {
            dc.PushOpacity(.24 * s.Study);
            dc.DrawEllipse(HauntArt.Light, null, new Point(foot.X, foot.Y - s.Anchor.Height * .39), s.Anchor.Width * .84, s.Anchor.Height * .73);
            dc.Pop();
        }
        // Distant apparition first, then the two principals, in front of the mist.
        for (int i = s.Presence.Length - 1; i >= 0; i--)
        {
            if (s.Presence[i] <= 0) continue;
            var frame = s.Place(i);
            Specter.Draw(dc, frame, i == 0 && s.Home, s.Presence[i] * (s.Home ? i == 2 ? .35 : i == 1 ? .95 : .98 : .43), s.Reduced);
        }
    }
}

internal sealed class Specter
{
    private static readonly Lazy<Specter> Reaper = new(() => new("reaper.png"));
    private static readonly Lazy<Specter> Wraith = new(() => new("wraith.png"));
    // A rigid head and hand above ten cloth strips. Each lower edge shares its exact
    // displacement with the next strip, so the hem can billow independently of the face.
    private readonly (BitmapSource Image, double Top, double Bottom)[] _strips = new (BitmapSource, double, double)[11];
    private static readonly Brush Hem = HauntArt.Freeze(new LinearGradientBrush
    {
        StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
        GradientStops = { new(Colors.White, 0), new(Colors.White, .38),
            new(Color.FromArgb(204, 255, 255, 255), .66), new(Color.FromArgb(20, 255, 255, 255), 1) }
    });

    private Specter(string name)
    {
        var image = HauntArt.Load(name);
        int top = 0;
        for (int i = 0; i < _strips.Length; i++)
        {
            int bottom = (int)Math.Round(image.PixelHeight * (.30 + .70 * i / 10));
            var crop = HauntArt.Freeze(new CroppedBitmap(image, new Int32Rect(0, top, image.PixelWidth, bottom - top)));
            _strips[i] = (crop, top / (double)image.PixelHeight, bottom / (double)image.PixelHeight);
            top = bottom;
        }
    }

    public static void Draw(DrawingContext dc, HauntSim.Figure f, bool reaper, double opacity, bool reduced)
    {
        var body = f.Body;
        var h = body.Height;
        dc.PushOpacity(opacity);
        dc.PushTransform(new RotateTransform(f.Tilt, body.X + body.Width / 2, body.Y + h / 2));
        dc.PushTransform(new TranslateTransform(body.X, body.Y));
        dc.PushOpacityMask(Hem);
        double freeCloth = reaper ? .30 : .5;
        double Shift(double v) => reduced ? 0 : (Math.Pow(Math.Max(0, (v - freeCloth) / (1 - freeCloth)), 1.4)
            + (reaper ? 0 : Math.Max(0, .34 - v) * 2)) *
            (Math.Sin(f.Phase * 2.4 - v * 5) + .3 * Math.Sin(f.Phase * 4 - v * 9)) * .072 * h;
        foreach (var strip in (reaper ? Reaper : Wraith).Value._strips)
        {
            double y = strip.Top * h, height = (strip.Bottom - strip.Top) * h;
            var dx = Shift(strip.Top);
            var shear = (Shift(strip.Bottom) - dx) / height;
            dc.PushTransform(new MatrixTransform(1, 0, shear, 1, dx, y));
            dc.DrawImage(strip.Image, new Rect(0, 0, body.Width, height + .30));
            dc.Pop();
        }
        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }
}

public sealed class HauntFront : FrameworkElement
{
    private readonly HauntSim _sim;
    private readonly SoulRibbon[] _ribbons = { new(), new(), new() };
    public HauntFront(HauntSim sim) { _sim = sim; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        var s = _sim;
        // Gate on the snapshot itself. Character dissolution never prolongs extraction.
        if (!s.Home || !s.Draining || s.Energy <= 0 || s.Anchor.Width <= 0) return;
        for (var i = 0; i < s.Presence.Length; i++)
        {
            if (s.Presence[i] <= 0) continue;
            var figure = s.Place(i);
            var source = i == 0 ? s.LeftSource : s.RightSource;
            var strength = s.Presence[i] * (i == 2 ? .45 : 1) * Math.Min(1, .26 + s.Energy / 12);
            _ribbons[i].Draw(dc, source, figure.Contact, s.Reduced ? 0 : s.Time, i, strength);
        }
    }
}
