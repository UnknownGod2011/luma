using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Windows.Point;

namespace Luma.Pet;

/// <summary>
/// The original Luma atlas (1536x2288, 8 columns x 11 rows of 192x208 cells) loaded once.
/// A greyscale twin is derived from the same pixels (luminance, alpha preserved) for the
/// haunted desaturation blend; no pixel of the original is edited or redrawn.
/// </summary>
public sealed class LumaAtlas
{
    public const int CellW = 192;
    public const int CellH = 208;
    public const int Columns = 8;
    public const int Rows = 11;

    private static readonly Lazy<LumaAtlas> Shared = new(() => new LumaAtlas());
    public static LumaAtlas Instance => Shared.Value;

    public BitmapSource Color { get; }
    public BitmapSource Grey { get; }
    private readonly CroppedBitmap[,] _color = new CroppedBitmap[Rows, Columns];
    private readonly CroppedBitmap[,] _grey = new CroppedBitmap[Rows, Columns];

    /// <summary>crystal-dance.js articulated pieces of idle frames 0..5: left, right, body, footLeft, footRight.</summary>
    public DancePiece[] DancePieces { get; }

    private LumaAtlas()
    {
        var decoder = new PngBitmapDecoder(new Uri("pack://application:,,,/Luma;component/Assets/luma-atlas.png"),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var source = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight, stride = w * 4;
        var pixels = new byte[stride * h];
        source.CopyPixels(pixels, stride, 0);

        var color = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        color.Freeze();
        Color = color;

        var grey = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Rec. 709 luminance on premultiplied-or-straight BGRA keeps alpha untouched.
            var l = (byte)Math.Clamp(0.0722 * pixels[i] + 0.7152 * pixels[i + 1] + 0.2126 * pixels[i + 2], 0, 255);
            grey[i] = grey[i + 1] = grey[i + 2] = l;
            grey[i + 3] = pixels[i + 3];
        }
        var greySource = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, grey, stride);
        greySource.Freeze();
        Grey = greySource;

        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Columns; c++)
            {
                var rect = new Int32Rect(c * CellW, r * CellH, CellW, CellH);
                var a = new CroppedBitmap(Color, rect); a.Freeze(); _color[r, c] = a;
                var b = new CroppedBitmap(Grey, rect); b.Freeze(); _grey[r, c] = b;
            }

        DancePieces = BuildDance();
    }

    public BitmapSource Frame(int row, int frame, bool grey)
    {
        row = Math.Clamp(row, 0, Rows - 1);
        frame = Math.Clamp(frame, 0, Columns - 1);
        return grey ? _grey[row, frame] : _color[row, frame];
    }

    public sealed record DancePiece(string Name, Point Root, Geometry Clip);

    private static readonly (string Name, Point Root, Point[] Shape)[] Feet =
    {
        ("footLeft", new(81, 197), new Point[] { new(55, 173), new(78, 161), new(98, 186), new(99, 208), new(48, 208) }),
        ("footRight", new(115, 197), new Point[] { new(102, 186), new(125, 161), new(146, 175), new(150, 208), new(101, 208) }),
    };

    private static readonly (string Name, Point Root, Point[] Shape)[] Regions =
    {
        ("left", new(82, 184), new Point[] { new(0, 0), new(63, 0), new(64, 112), new(88, 164), new(83, 190), new(0, 184) }),
        ("right", new(113, 188), new Point[] { new(131, 0), new(192, 0), new(192, 184), new(124, 194), new(109, 168), new(131, 110) }),
        ("body", new(96, 194), new Point[] { new(63, 0), new(131, 0), new(131, 110), new(113, 167), new(128, 182), new(192, 182), new(192, 208), new(0, 208), new(0, 176), new(66, 174), new(63, 112) }),
    };

    private static Geometry Polygon(Point[] points)
    {
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
        foreach (var p in points.Skip(1)) figure.Segments.Add(new LineSegment(p, true));
        var geometry = new PathGeometry(new[] { figure });
        geometry.Freeze();
        return geometry;
    }

    private static DancePiece[] BuildDance()
    {
        var feet = Geometry.Combine(Polygon(Feet[0].Shape), Polygon(Feet[1].Shape), GeometryCombineMode.Union, null);
        var pieces = new List<DancePiece>();
        foreach (var (name, root, shape) in Regions.Concat(Feet))
        {
            Geometry clip = Polygon(shape);
            if (!name.StartsWith("foot", StringComparison.Ordinal))
                clip = Geometry.Combine(clip, feet, GeometryCombineMode.Exclude, null);
            clip.Freeze();
            pieces.Add(new DancePiece(name, root, clip));
        }
        return pieces.ToArray();
    }
}
