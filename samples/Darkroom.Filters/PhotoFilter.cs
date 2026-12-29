namespace Darkroom.Filters;

/// <summary>
/// The edits, pixel by pixel. Everything that depends on the place in the photo (vignette and grain) is worked out from
/// the row and column in the whole photo, so strips edited apart fit together without a seam.
/// </summary>
/// <remarks>Whole numbers with 10 bits behind the point: faster than floating point, and exact enough for 8-bit color.</remarks>
public sealed class PhotoFilter
{
    private readonly byte[] tones;
    private readonly int red;
    private readonly int blue;
    private readonly int saturation;
    private readonly int vignette;
    private readonly int grain;
    private readonly int width;
    private readonly int height;
    private readonly int[] fromMiddle;

    public PhotoFilter(byte[] tones, int warmth, int saturation, int vignette, int grain, int width, int height)
    {
        this.tones = tones;
        this.vignette = vignette;
        this.grain = grain;
        this.width = width;
        this.height = height;
        red = 1024 + warmth * 256 / 100;
        blue = 1024 - warmth * 256 / 100;
        this.saturation = 1024 + saturation * 1024 / 100;

        // How dark each column gets, once per strip instead of once per pixel.
        fromMiddle = new int[width];
        for (var x = 0; x < width; x++)
        {
            fromMiddle[x] = Square(x, width);
        }
    }

    /// <summary>Edits one row in place. <paramref name="start"/> is where it begins in <paramref name="rgba"/>.</summary>
    public void Apply(byte[] rgba, int start, int row)
    {
        var down = Square(row, height);
        for (var x = 0; x < width; x++, start += 4)
        {
            int r = tones[Clamp((rgba[start] * red) >> 10)];
            int g = tones[rgba[start + 1]];
            int b = tones[Clamp((rgba[start + 2] * blue) >> 10)];

            // How bright the eye sees each color.
            var grey = (54 * r + 183 * g + 19 * b) >> 8;
            r = grey + (((r - grey) * saturation) >> 10);
            g = grey + (((g - grey) * saturation) >> 10);
            b = grey + (((b - grey) * saturation) >> 10);

            if (vignette > 0)
            {
                var light = 1024 - (fromMiddle[x] + down) * vignette / 128;
                r = (r * light) >> 10;
                g = (g * light) >> 10;
                b = (b * light) >> 10;
            }

            if (grain > 0)
            {
                var speck = (Noise(x, row) - 128) * grain / 256;
                r += speck;
                g += speck;
                b += speck;
            }

            rgba[start] = Clamp(r);
            rgba[start + 1] = Clamp(g);
            rgba[start + 2] = Clamp(b);
        }
    }

    // 0 in the middle, 512 at the edge.
    private static int Square(int at, int size)
    {
        var part = (2.0 * at + 1 - size) / size;
        return (int)(512 * part * part);
    }

    // The same speck at the same place every time, or the grain would swim while a slider moves.
    private static int Noise(int x, int y)
    {
        unchecked
        {
            var n = (uint)x * 374761393u + (uint)y * 668265263u;
            n = (n ^ (n >> 13)) * 1274126177u;
            return (int)((n ^ (n >> 16)) & 255);
        }
    }

    private static byte Clamp(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
}
