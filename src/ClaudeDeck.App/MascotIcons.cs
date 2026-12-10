using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Shape = Microsoft.UI.Xaml.Shapes.Path;

namespace ClaudeDeck.App;

/// <summary>
/// The mascot as the taskbar shows it: still ("idle"), sweating in two frames ("working-1",
/// "working-2": drops on one side, then the other) and with an amber dot ("waiting"). The same
/// drawing as the browser version's window icon (public/app.js, "window icon"): a 16 x 16 square
/// with the 14 x 10 grid at 1,3. Each icon holds the sizes Windows picks from, each drawn at its
/// own size, the grid with crisp edges and the drops and dot smoothed. The title bar's mascot
/// (MainWindow.xaml) takes its drops from here too, so the two always match.
/// </summary>
internal static class MascotIcons
{
    public static readonly string[] Names = ["idle", "working-1", "working-2", "waiting"];
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64];

    // 14 x 10 grid: B = body, E = eye, . = clear. The same grid as the brand mark.
    private static readonly string[] Grid =
    [
        "..BBBBBBBBBB..",
        "..BBBBBBBBBB..",
        "..BBEBBBBEBB..",
        "..BBEBBBBEBB..",
        "BBBBBBBBBBBBBB",
        "BBBBBBBBBBBBBB",
        "..BBBBBBBBBB..",
        "..BBBBBBBBBB..",
        "..B.B....B.B..",
        "..B.B....B.B..",
    ];

    /// <summary>
    /// The drops of the first frame, in the grid's units: where the round part is, which way the
    /// tip points (degrees, clockwise from up) and how big. One big drop and two small ones by the
    /// head's top-right corner; the second frame is the same mirrored across the grid.
    /// </summary>
    public static readonly (double X, double Y, double Angle, double Scale)[] Drops =
        [(13.9, -1.3, -135, 1.8), (10.4, -1.6, 195, 1.15), (14.1, 1.7, -100, 1.25)];

    /// <summary>A teardrop: its round part (radius 0.6) centered on 0,0, its tip at 0,-1.3.</summary>
    public const string DropPath = "M0,-1.3 C0.45,-0.75 0.6,-0.35 0.6,0 A0.6,0.6 0 1 1 -0.6,0 C-0.6,-0.35 -0.45,-0.75 0,-1.3 Z";
    private const double DropStrokeHalf = 0.09; // the outline, 0.18 wide

    // Colors as 0xAARRGGBB.
    private const uint Body = 0xFFD97757, Eye = 0xFF141413, DropFill = 0xFF8FD6D3, DropLine = 0xFF4F9D9A, Gleam = 0xD9FFFFFF, Dot = 0xFFF0B545, DotRing = 0xFF141413;

    /// <summary>The icon file for one of <see cref="Names"/>, every size in it.</summary>
    public static byte[] Ico(string name) => Pack(Sizes.Select(size => (size, Draw(name, size))).ToList());

    /// <summary>The drops of the first frame as shapes, for the title bar's mascot (in the grid's units).</summary>
    public static void AddDrops(Canvas canvas)
    {
        foreach (var (x, y, angle, scale) in Drops)
        {
            var drop = new Canvas { RenderTransform = new CompositeTransform { TranslateX = x, TranslateY = y, Rotation = angle, ScaleX = scale, ScaleY = scale } };
            drop.Children.Add(new Shape
            {
                Fill = Brush(DropFill), Stroke = Brush(DropLine), StrokeThickness = DropStrokeHalf * 2,
                Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), DropPath),
            });
            drop.Children.Add(new Shape { Fill = Brush(Gleam), Data = new EllipseGeometry { Center = new Windows.Foundation.Point(-0.22, -0.1), RadiusX = 0.14, RadiusY = 0.24 } });
            canvas.Children.Add(drop);
        }
    }

    private static SolidColorBrush Brush(uint argb) =>
        new(Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    // ---- drawing --------------------------------------------------------------------------------
    private const int Samples = 4; // per side of a pixel, for the drops and the dot

    private static uint[] Draw(string name, int size)
    {
        var pixels = new uint[size * size];
        var unit = size / 16.0;
        for (var py = 0; py < size; py++)
            for (var px = 0; px < size; px++)
            {
                // The grid: the cell under the pixel's center, so its edges stay crisp at any size.
                var col = (int)Math.Floor((px + 0.5) / unit - 1);
                var row = (int)Math.Floor((py + 0.5) / unit - 3);
                var under = row is >= 0 and < 10 && col is >= 0 and < 14 && Grid[row][col] != '.' ? (Grid[row][col] == 'E' ? Eye : Body) : 0u;
                if (name == "idle")
                {
                    pixels[py * size + px] = under;
                    continue;
                }
                // The drops or the dot over it, smoothed: the average of a few points in the pixel.
                double a = 0, r = 0, g = 0, b = 0;
                for (var sy = 0; sy < Samples; sy++)
                    for (var sx = 0; sx < Samples; sx++)
                    {
                        var u = (px + (sx + 0.5) / Samples) / unit;
                        var v = (py + (sy + 0.5) / Samples) / unit;
                        var c = Over(name, u, v) ?? under;
                        var alpha = (c >> 24) / 255.0;
                        a += alpha;
                        r += ((c >> 16) & 0xFF) * alpha;
                        g += ((c >> 8) & 0xFF) * alpha;
                        b += (c & 0xFF) * alpha;
                    }
                pixels[py * size + px] = a == 0 ? 0u
                    : ((uint)Math.Round(a / (Samples * Samples) * 255) << 24) | ((uint)Math.Round(r / a) << 16) | ((uint)Math.Round(g / a) << 8) | (uint)Math.Round(b / a);
            }
        return pixels;
    }

    /// <summary>What the drops or the dot put at a point of the 16 x 16 square; null where they put nothing.</summary>
    private static uint? Over(string name, double u, double v)
    {
        if (name == "waiting")
        {
            var d = Math.Sqrt((u - 12.2) * (u - 12.2) + (v - 12.2) * (v - 12.2));
            return d <= 2.5 ? Dot : d <= 3.5 ? DotRing : null;
        }
        // The grid's units; the second frame is the first mirrored.
        var gx = u - 1;
        var gy = v - 3;
        if (name == "working-2") gx = 14 - gx;
        uint? hit = null;
        foreach (var (x, y, angle, scale) in Drops)
        {
            // Into the drop's own units: undo its move, turn and size.
            var t = angle * Math.PI / 180;
            var dx = gx - x;
            var dy = gy - y;
            var lx = (dx * Math.Cos(t) + dy * Math.Sin(t)) / scale;
            var ly = (-dx * Math.Sin(t) + dy * Math.Cos(t)) / scale;
            if (lx is < -0.75 or > 0.75 || ly is < -1.45 or > 0.75) continue;
            if (ToOutline(lx, ly) <= DropStrokeHalf) hit = DropLine;
            else if (InDrop(lx, ly))
            {
                var e = (lx + 0.22) / 0.14 * ((lx + 0.22) / 0.14) + (ly + 0.1) / 0.24 * ((ly + 0.1) / 0.24);
                hit = e <= 1 ? Blend(Gleam, DropFill) : DropFill;
            }
        }
        return hit;
    }

    private static uint Blend(uint top, uint below)
    {
        var a = (top >> 24) / 255.0;
        uint Mix(int shift) => (uint)Math.Round(((top >> shift) & 0xFF) * a + ((below >> shift) & 0xFF) * (1 - a));
        return 0xFF000000 | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
    }

    // The drop's right side, tip to widest point: the curve of DropPath, as points.
    private static readonly (double X, double Y)[] Side = Enumerable.Range(0, 33).Select(i =>
    {
        var t = i / 32.0;
        var s = 1 - t;
        return (3 * s * s * t * 0.45 + 3 * s * t * t * 0.6 + t * t * t * 0.6, s * s * s * -1.3 + 3 * s * s * t * -0.75 + 3 * s * t * t * -0.35);
    }).ToArray();

    // The whole outline: down the right side, round the bottom, up the left side.
    private static readonly (double X, double Y)[] Outline = Side
        .Concat(Enumerable.Range(1, 31).Select(i => (0.6 * Math.Cos(Math.PI * i / 32), 0.6 * Math.Sin(Math.PI * i / 32))))
        // Enumerable.Reverse by name: on an array, newer C# takes .Reverse() as the in-place span one.
        .Concat(Enumerable.Reverse(Side).Select(p => (-p.X, p.Y)))
        .ToArray();

    private static bool InDrop(double x, double y)
    {
        if (y > 0) return x * x + y * y <= 0.36;
        if (y < -1.3) return false;
        for (var i = 1; i < Side.Length; i++)
            if (y <= Side[i].Y)
            {
                var (x0, y0) = Side[i - 1];
                var (x1, y1) = Side[i];
                var half = y1 == y0 ? x1 : x0 + (x1 - x0) * (y - y0) / (y1 - y0);
                return Math.Abs(x) <= half;
            }
        return false;
    }

    private static double ToOutline(double x, double y)
    {
        var best = double.MaxValue;
        for (var i = 1; i < Outline.Length; i++)
        {
            var (x0, y0) = Outline[i - 1];
            var (x1, y1) = Outline[i];
            var lx = x1 - x0;
            var ly = y1 - y0;
            var along = Math.Clamp(((x - x0) * lx + (y - y0) * ly) / (lx * lx + ly * ly), 0, 1);
            var ex = x0 + along * lx - x;
            var ey = y0 + along * ly - y;
            best = Math.Min(best, ex * ex + ey * ey);
        }
        return Math.Sqrt(best);
    }

    // ---- the .ico file ------------------------------------------------------------------------
    private static int MaskRow(int size) => (size + 31) / 32 * 4;

    private static int ImageBytes(int size) => 40 + size * size * 4 + MaskRow(size) * size;

    /// <summary>Several 32-bit images as one .ico file: the header, a directory entry each, then each bitmap (bottom row first) and an empty mask.</summary>
    private static byte[] Pack(IReadOnlyList<(int Size, uint[] Pixels)> images)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)images.Count);
        var offset = 6 + 16 * images.Count;
        foreach (var (size, _) in images)
        {
            writer.Write((byte)size); writer.Write((byte)size); writer.Write((byte)0); writer.Write((byte)0);
            writer.Write((short)1); writer.Write((short)32); writer.Write(ImageBytes(size)); writer.Write(offset);
            offset += ImageBytes(size);
        }
        foreach (var (size, pixels) in images)
        {
            writer.Write(40); writer.Write(size); writer.Write(size * 2); writer.Write((short)1); writer.Write((short)32);
            writer.Write(0); writer.Write(size * size * 4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (var y = size - 1; y >= 0; y--)
                for (var x = 0; x < size; x++)
                    writer.Write(pixels[y * size + x]);
            writer.Write(new byte[MaskRow(size) * size]);
        }
        return stream.ToArray();
    }
}
