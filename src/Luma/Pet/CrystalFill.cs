using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Luma.Pet;

/// <summary>Each sprite reuses one small BGRA surface. Only the feather rows need pixel blending.</summary>
internal sealed class CrystalFill
{
    private const int Width = LumaAtlas.CellW, Height = LumaAtlas.CellH, Stride = Width * 4;
    private readonly byte[] _colour = new byte[Stride * Height], _grey = new byte[Stride * Height], _output = new byte[Stride * Height];
    private readonly WriteableBitmap _mixed = new(Width, Height, 96, 96, PixelFormats.Bgra32, null);
    private BitmapSource _source, _mono;
    private int _top, _bottom;
    private double _lastBoundary = double.NaN;
    public double Level { get; private set; }

    public BitmapSource Frame(LumaAtlas atlas, int row, int frame, double level)
    {
        var source = atlas.Frame(row, frame, false);
        if (_source != source)
        {
            _source = source;
            _mono = atlas.Frame(row, frame, true);
            source.CopyPixels(_colour, Stride, 0);
            _mono.CopyPixels(_grey, Stride, 0);
            _top = Height;
            _bottom = 0;
            for (var y = 0; y < Height; y++)
                for (var i = y * Stride + 3; i < (y + 1) * Stride; i += 4)
                    if (_colour[i] >= 32)
                    {
                        _top = Math.Min(_top, y);
                        _bottom = y + 1;
                        break;
                    }
            _lastBoundary = double.NaN;
        }

        Level = Math.Clamp(level, 0, 1);
        if (Level <= 0) return _mono;
        if (Level >= 1 || _bottom <= _top) return _source;
        var boundary = _bottom - Level * (_bottom - _top);
        if (Math.Abs(boundary - _lastBoundary) < 0.04) return _mixed;
        _lastBoundary = boundary;
        const double feather = 4;
        var first = Math.Clamp((int)Math.Floor(boundary - feather / 2), 0, Height);
        var last = Math.Clamp((int)Math.Ceiling(boundary + feather / 2), first, Height);
        Buffer.BlockCopy(_grey, 0, _output, 0, first * Stride);
        Buffer.BlockCopy(_colour, last * Stride, _output, last * Stride, (Height - last) * Stride);
        for (var y = first; y < last; y++)
        {
            var t = Math.Clamp((y + .5 - boundary) / feather + .5, 0, 1);
            t = t * t * (3 - 2 * t);
            for (var i = y * Stride; i < (y + 1) * Stride; i += 4)
            {
                for (var channel = 0; channel < 3; channel++)
                    _output[i + channel] = (byte)Math.Round(_grey[i] + (_colour[i + channel] - _grey[i]) * t);
                _output[i + 3] = _colour[i + 3];
            }
        }
        _mixed.WritePixels(new Int32Rect(0, 0, Width, Height), _output, Stride, 0);
        return _mixed;
    }

    // Sample a real opaque facet in the remaining blue portion, including the final sliver.
    public Point SourcePoint(double side)
    {
        int y = Math.Clamp((int)(_bottom - Level * (_bottom - _top) * .43), 0, Math.Max(0, _bottom - 1));
        int preferred = (int)(Width * (.5 + .13 * side));
        for (var distance = 0; distance < Width; distance++)
        {
            var x = preferred + distance;
            if (x < Width && _colour[y * Stride + x * 4 + 3] >= 32) return new Point(x, y);
            x = preferred - distance;
            if (x >= 0 && _colour[y * Stride + x * 4 + 3] >= 32) return new Point(x, y);
        }
        return new Point(preferred, y);
    }
}
