using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Windows.Point;

namespace Luma.Pet;

/// <summary>
/// Draws one Luma frame from the original atlas. A vertical fill follows the visible facets; dance uses the articulated crystal-dance pieces; tears are tiny
/// procedural droplets under the measured eye positions. Hit testing follows the drawn image.
/// </summary>
public sealed class LumaSprite : FrameworkElement
{
    private PetPose _pose = new(0, 0, 0, 0, 0, 1, 1, 1, 0.1, null, false, -1);
    private readonly CrystalFill _fill = new();
    private BitmapSource _frame;
    private double _level = 1, _startLevel = 1, _target = double.NaN, _changedAt;
    private double _clock;

    public LumaSprite()
    {
        SnapsToDevicePixels = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Focusable = false;
    }

    /// <summary>Displayed crystal width in DIPs (height follows the 192:208 cell ratio).</summary>
    public double SpriteWidth { get; set; } = 116;
    public double SpriteHeight => SpriteWidth * LumaAtlas.CellH / LumaAtlas.CellW;
    /// <summary>Distance from the element bottom to the sprite's bottom edge.</summary>
    public double BottomInset { get; set; }

    public Rect SpriteRect => new((ActualWidth - SpriteWidth) / 2, ActualHeight - BottomInset - SpriteHeight, SpriteWidth, SpriteHeight);

    public void Update(PetPose pose, double level, double clockMs)
    {
        _pose = pose;
        level = Math.Clamp(level, 0, 1);
        if (double.IsNaN(_target) || clockMs - _clock > 1000 || level is 0 or 1) _level = level;
        if (level != _target)
        {
            _startLevel = _level;
            _target = level;
            _changedAt = clockMs;
        }
        _level = _startLevel + (_target - _startLevel) * Math.Clamp((clockMs - _changedAt) / 150, 0, 1);
        _clock = clockMs;
        _frame = _fill.Frame(LumaAtlas.Instance, pose.Row, pose.Frame, _level);
        InvalidateVisual();
    }

    public Point ExtractionPoint(double side)
    {
        var sample = _fill.SourcePoint(side);
        var rect = SpriteRect;
        var scale = SpriteWidth / LumaAtlas.CellW;
        var pivot = new Point(rect.X + rect.Width * .5, rect.Y + rect.Height * .94);
        var matrix = Matrix.Identity;
        matrix.ScaleAt(_pose.ScaleX, _pose.ScaleY, pivot.X, pivot.Y);
        matrix.RotateAt(_pose.Rotate, pivot.X, pivot.Y);
        matrix.Translate(_pose.Dx * SpriteWidth / 150, _pose.Dy * SpriteWidth / 150);
        return matrix.Transform(new Point(rect.X + sample.X * scale, rect.Y + sample.Y * scale));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var atlas = LumaAtlas.Instance;
        var rect = SpriteRect;
        var s = SpriteWidth / LumaAtlas.CellW;
        // Dance x offsets were authored for a 150 px web pet; keep the same proportion.
        var unit = SpriteWidth / 150.0;
        var pivot = new Point(rect.X + rect.Width * 0.5, rect.Y + rect.Height * 0.94);

        dc.PushTransform(new TranslateTransform(_pose.Dx * unit, _pose.Dy * unit));
        dc.PushTransform(new RotateTransform(_pose.Rotate, pivot.X, pivot.Y));
        dc.PushTransform(new ScaleTransform(_pose.ScaleX, _pose.ScaleY, pivot.X, pivot.Y));
        dc.PushOpacity(_pose.Opacity);

        if (_pose.Dance is { } dance && (Math.Abs(dance.Left) + Math.Abs(dance.Right) + Math.Abs(dance.FootLeft) + Math.Abs(dance.FootRight)) >= .01)
        {
            dc.PushTransform(new TranslateTransform(rect.X, rect.Y));
            dc.PushTransform(new ScaleTransform(s, s));
            DrawDance(dc, atlas.DancePieces, dance, _frame ?? atlas.Frame(0, dance.Frame, false));
            dc.Pop(); dc.Pop();
        }
        else
        {
            dc.DrawImage(_frame ?? atlas.Frame(_pose.Row, _pose.Frame, false), rect);
            if (_pose.Shimmer >= 0) DrawShimmer(dc, atlas.Frame(_pose.Row, _pose.Frame, grey: false), rect, _pose.Shimmer);
        }

        if (_pose.Tears) DrawTears(dc, rect, s);

        dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
    }

    private static void DrawDance(DrawingContext dc, LumaAtlas.DancePiece[] pieces, DancePose pose, BitmapSource frame)
    {
        foreach (var piece in pieces)
        {
            var isFoot = piece.Name.StartsWith("foot", StringComparison.Ordinal);
            var offset = isFoot ? (piece.Name == "footLeft" ? pose.FootLeft : pose.FootRight) : 0;
            var angle = isFoot ? (piece.Name == "footLeft" ? -pose.ToeLeft : pose.ToeRight)
                : piece.Name == "left" ? pose.Left : piece.Name == "right" ? pose.Right : 0;
            dc.PushTransform(new TranslateTransform(piece.Root.X + offset, piece.Root.Y));
            dc.PushTransform(new RotateTransform(angle));
            dc.PushTransform(new TranslateTransform(-piece.Root.X, -piece.Root.Y));
            dc.PushClip(piece.Clip);
            dc.DrawImage(frame, new Rect(0, 0, LumaAtlas.CellW, LumaAtlas.CellH));
            dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
        }
    }

    // luma.js shimmer: a 48 px icy band sweeping across the art, composited source-atop.
    private static void DrawShimmer(DrawingContext dc, BitmapSource frame, Rect rect, double progress)
    {
        var x = rect.X + (progress * 340 - 80) * rect.Width / LumaAtlas.CellW;
        var band = 24 * rect.Width / LumaAtlas.CellW;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(x - band, 0), EndPoint = new Point(x + band, 0), MappingMode = BrushMappingMode.Absolute,
            GradientStops = { new GradientStop(Color.FromArgb(0, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x88, 0xd6, 0xf8, 0xff), .5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
        };
        dc.PushOpacityMask(new ImageBrush(frame) { Viewport = rect, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill });
        dc.DrawRectangle(brush, null, rect);
        dc.Pop();
    }

    private static readonly Brush TearFill = Freeze(new LinearGradientBrush(Color.FromArgb(125, 170, 203, 220), Color.FromArgb(217, 236, 246, 250), 90));
    private static readonly Pen TearEdge = FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(140, 60, 120, 180)), 0.6));

    private void DrawTears(DrawingContext dc, Rect rect, double s)
    {
        // Outer lower lids in the original error-row frames. The exhausted pose bows
        // its eyes about 35 cell pixels below the neutral pair.
        var (left, right) = _pose.Frame switch
        {
            1 => (new Point(82, 99), new Point(116, 99)),
            2 => (new Point(84, 111), new Point(118, 111)),
            5 => (new Point(82, 114), new Point(117, 114)),
            _ => (new Point(84, 127), new Point(119, 127))
        };
        for (var i = 0; i < 2; i++)
        {
            var eye = i == 0 ? left : right;
            var phase = (_clock / 2600.0 + i * 0.5) % 1.0;
            if (phase > 0.7) continue;
            var fall = phase / 0.7;
            var size = Math.Max(.75, 2.65 * s) * (.6 + .4 * fall);
            var x = rect.X + (eye.X + (i == 0 ? -1 : 1) * fall * 2) * s;
            var y = rect.Y + eye.Y * s + fall * fall * 18 * s;
            var alpha = fall < 0.15 ? fall / 0.15 : 1 - Math.Max(0, (fall - 0.6) / 0.4);
            dc.PushOpacity(Math.Clamp(alpha, 0, 1));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(x, y - size), true, true);
                g.BezierTo(new Point(x + size * 0.9, y - size * 0.1), new Point(x + size * 0.7, y + size * 0.9), new Point(x, y + size * 0.9), true, true);
                g.BezierTo(new Point(x - size * 0.7, y + size * 0.9), new Point(x - size * 0.9, y - size * 0.1), new Point(x, y - size), true, true);
            }
            geometry.Freeze();
            dc.DrawGeometry(TearFill, TearEdge, geometry);
            dc.Pop();
        }
    }

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }
    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }
}
