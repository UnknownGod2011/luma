using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Windows.Point;

namespace Luma.Effects;

/// <summary>A folded, translucent volume sampled along a curved spine. Texture coordinates advect
/// toward the mouth while the spine follows both actors. Only the ribbon's small bounds are rasterized.</summary>
internal sealed class SoulRibbon
{
    private const int Segments = 40, TextureWidth = 512, TextureHeight = 128;
    private static readonly Lazy<int[]> Silk = new(BuildTexture);
    private readonly Point[] _spine = new Point[Segments + 1];
    private readonly Vertex[] _left = new Vertex[Segments + 1], _right = new Vertex[Segments + 1];
    private readonly record struct Vertex(double X, double Y, double U, double V);
    private WriteableBitmap _surface;
    private int[] _pixels;

    // Seamless density field for gauzy sheets and fine bright filaments. RGB is premultiplied
    // once at load time. Moving the UVs draws elongated waves down the whole stream.
    private static int[] BuildTexture()
    {
        var pixels = new int[TextureWidth * TextureHeight];
        for (int x = 0; x < TextureWidth; x++)
        {
            double a = x * Math.Tau / TextureWidth;
            for (int y = 0; y < TextureHeight; y++)
            {
                double v = 2.0 * y / (TextureHeight - 1) - 1;
                double centre = .14 * Math.Sin(a + .8) + .08 * Math.Sin(2 * a - .2);
                double d = v - centre;
                double fog = Math.Exp(-8 * d * d) * (.65 + .23 * Math.Sin(a - .5) + .12 * Math.Sin(3 * a + v * 8));
                double silk = 0;
                for (int k = 0; k < 9; k++)
                {
                    double fold = centre + (.14 + .032 * k) * Math.Sin(a + k * 1.59 + .45 * Math.Sin(2 * a + k))
                        + .075 * Math.Cos(3 * a + k * .83);
                    double width = .025 + .013 * (k % 4);
                    double offset = (v - fold) / width;
                    silk += Math.Exp(-offset * offset) * (.27 + .22 * Math.Sin(a + k * 1.87));
                }
                double core = (d - .065 * Math.Sin(2 * a + .7)) / .042;
                silk += Math.Exp(-core * core) * (.75 + .47 * Math.Sin(a - .4));
                double edge = Math.Clamp((1 - Math.Abs(v)) * 5, 0, 1);
                double alpha = (1 - Math.Exp(-.69 * fog - 1.62 * silk)) * edge;
                double hot = 1 - Math.Exp(-1.75 * silk);
                int channel(double value) => (int)Math.Round(value * alpha);
                int b = channel(240 + hot * 15), g = channel(133 + hot * 117), r = channel(43 + hot * 207);
                pixels[y * TextureWidth + x] = ((int)Math.Round(255 * alpha) << 24) | (r << 16) | (g << 8) | b;
            }
        }
        return pixels;
    }

    public void Draw(DrawingContext dc, Point from, Point to, double time, int seed, double strength)
    {
        var delta = to - from;
        double length = delta.Length;
        if (length < 8) return;
        double side = seed == 0 ? -1 : 1;
        double phase = time * .93 + seed * 2.12;
        double width = Math.Clamp(length * .14, 10, 30);
        var first = from + new Vector(side * length * .46, length * (.10 + .10 * Math.Sin(phase)));
        var second = to + new Vector(-side * length * (.24 + .08 * Math.Cos(phase)), length * .51);
        for (int i = 0; i <= Segments; i++)
        {
            double u = i / (double)Segments, v = 1 - u;
            var p = new Point(v*v*v*from.X + 3*v*v*u*first.X + 3*v*u*u*second.X + u*u*u*to.X,
                v*v*v*from.Y + 3*v*v*u*first.Y + 3*v*u*u*second.Y + u*u*u*to.Y);
            var envelope = Math.Sin(Math.PI * u);
            p.Y += length * .057 * envelope * Math.Sin(9 * u - phase * 1.5);
            _spine[i] = p;
        }

        // Limit work for unusually large monitor/window sizes. One reusable surface per receiver.
        double scale = Math.Min(1.4, 550 / (length + 2 * width + 1));
        var bounds = Rect.Empty;
        for (int i = 0; i <= Segments; i++)
        {
            double u = i / (double)Segments;
            var tangent = _spine[Math.Min(Segments, i + 1)] - _spine[Math.Max(0, i - 1)];
            if (tangent.LengthSquared < .0001) tangent = delta;
            tangent.Normalize();
            var normal = new Vector(-tangent.Y, tangent.X);
            // A broad veil peels out of the facet and twists down to a thread inside the hood.
            double opening = .12 + Math.Pow(Math.Sin(Math.PI * u), .68) * (.94 + .22 * Math.Sin(phase - 6 * u));
            double radius = width * opening;
            var l = _spine[i] + normal * radius;
            var r = _spine[i] - normal * radius;
            bounds.Union(l); bounds.Union(r);
            double flow = TextureWidth * (u * 1.26 - time * .49 + seed * .39);
            _left[i] = new(l.X, l.Y, flow, 0);
            _right[i] = new(r.X, r.Y, flow, TextureHeight - 1);
        }

        bounds.Inflate(1, 1);
        int w = (int)Math.Ceiling(bounds.Width * scale), h = (int)Math.Ceiling(bounds.Height * scale);
        if (_surface == null || w > _surface.PixelWidth || h > _surface.PixelHeight)
        {
            int sw = Math.Max(_surface?.PixelWidth ?? 0, (w + 31) / 32 * 32);
            int sh = Math.Max(_surface?.PixelHeight ?? 0, (h + 31) / 32 * 32);
            _surface = new WriteableBitmap(sw, sh, 96, 96, PixelFormats.Pbgra32, null);
            _pixels = new int[sw * sh];
        }
        int stride = _surface.PixelWidth;
        Array.Clear(_pixels, 0, stride * h);
        Vertex Local(Vertex v) => v with { X = (v.X - bounds.X) * scale, Y = (v.Y - bounds.Y) * scale };
        var left = Local(_left[0]);
        var right = Local(_right[0]);
        var texture = Silk.Value;
        for (var i = 1; i <= Segments; i++)
        {
            var nextL = Local(_left[i]);
            var nextR = Local(_right[i]);
            Triangle(left, right, nextL, stride, texture);
            Triangle(nextL, right, nextR, stride, texture);
            left = nextL; right = nextR;
        }
        _surface.WritePixels(new Int32Rect(0, 0, w, h), _pixels, stride * 4, 0);
        dc.PushOpacity(strength);
        dc.PushClip(new RectangleGeometry(new Rect(bounds.X, bounds.Y, w / scale, h / scale)));
        dc.DrawImage(_surface, new Rect(bounds.X, bounds.Y, stride / scale, _surface.PixelHeight / scale));
        dc.Pop();
        dc.DrawEllipse(HauntArt.Light, null, from, width * .95, width * 1.1);
        dc.DrawEllipse(HauntArt.Light, null, to, width * .75, width * .82);
        dc.Pop();
    }

    // Scan convert the two triangles of each strip. UVs are continuous across shared edges.
    private void Triangle(Vertex a, Vertex b, Vertex c, int stride, int[] texture)
    {
        if (a.Y > b.Y) (a, b) = (b, a);
        if (b.Y > c.Y) (b, c) = (c, b);
        if (a.Y > b.Y) (a, b) = (b, a);
        int start = (int)Math.Ceiling(a.Y - .5), end = (int)Math.Ceiling(c.Y - .5);
        for (int y = start; y < end; y++)
        {
            var left = OnEdge(a, c, y + .5);
            var right = y + .5 < b.Y ? OnEdge(a, b, y + .5) : OnEdge(b, c, y + .5);
            if (left.X > right.X) (left, right) = (right, left);
            int x0 = (int)Math.Ceiling(left.X - .5), x1 = (int)Math.Ceiling(right.X - .5);
            if (x1 <= x0) continue;
            double inverse = 1 / (right.X - left.X);
            double du = (right.U - left.U) * inverse, dv = (right.V - left.V) * inverse;
            double u = left.U + du * (x0 + .5 - left.X), v = left.V + dv * (x0 + .5 - left.X);
            for (int x = x0; x < x1; x++, u += du, v += dv)
                _pixels[y * stride + x] = texture[Math.Clamp((int)v, 0, TextureHeight - 1) * TextureWidth + ((int)Math.Floor(u) & (TextureWidth - 1))];
        }
    }

    private static Vertex OnEdge(Vertex a, Vertex b, double y)
    {
        double t = (y - a.Y) / (b.Y - a.Y);
        return new(a.X + (b.X - a.X) * t, y, a.U + (b.U - a.U) * t, a.V + (b.V - a.V) * t);
    }
}
