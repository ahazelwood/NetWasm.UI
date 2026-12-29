using System;
using System.Collections.Generic;

namespace Darkroom;

/// <summary>A smooth line through the points of a tone curve.</summary>
public static class ToneCurve
{
    /// <summary>
    /// The curve's value for each of the 256 tones. It never overshoots: between two points it stays between their values
    /// (Fritsch and Carlson's monotone cubic). An ordinary spline would bulge past a steep point and turn tones around.
    /// </summary>
    public static byte[] Values(IReadOnlyList<CurvePoint> points)
    {
        var count = points.Count;
        var slopes = new double[count - 1];
        for (var i = 0; i < count - 1; i++)
        {
            slopes[i] = (double)(points[i + 1].Out - points[i].Out) / (points[i + 1].In - points[i].In);
        }

        var tangents = new double[count];
        tangents[0] = slopes[0];
        tangents[count - 1] = slopes[count - 2];
        for (var i = 1; i < count - 1; i++)
        {
            tangents[i] = slopes[i - 1] * slopes[i] <= 0 ? 0 : (slopes[i - 1] + slopes[i]) / 2;
        }

        for (var i = 0; i < count - 1; i++)
        {
            if (slopes[i] == 0)
            {
                tangents[i] = tangents[i + 1] = 0;
                continue;
            }

            double a = tangents[i] / slopes[i], b = tangents[i + 1] / slopes[i];
            var size = a * a + b * b;
            if (size > 9)
            {
                var shrink = 3 / Math.Sqrt(size);
                tangents[i] = shrink * a * slopes[i];
                tangents[i + 1] = shrink * b * slopes[i];
            }
        }

        var values = new byte[256];
        var part = 0;
        for (var tone = 0; tone < 256; tone++)
        {
            while (part < count - 2 && tone > points[part + 1].In)
            {
                part++;
            }

            double from = points[part].In, width = points[part + 1].In - from;
            var t = (tone - from) / width;
            var value = (1 + 2 * t) * (1 - t) * (1 - t) * points[part].Out + t * (1 - t) * (1 - t) * width * tangents[part]
                + t * t * (3 - 2 * t) * points[part + 1].Out + t * t * (t - 1) * width * tangents[part + 1];
            values[tone] = (byte)Math.Clamp((int)(value + 0.5), 0, 255);
        }

        return values;
    }
}
