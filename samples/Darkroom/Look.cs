using System;
using System.Collections.Generic;

namespace Darkroom;

/// <summary>A point of the tone curve: the tone <paramref name="In"/> becomes <paramref name="Out"/>, both 0 to 255.</summary>
public readonly record struct CurvePoint(int In, int Out);

/// <summary>
/// Every setting of an edit. It never changes: moving a slider makes a new one. So undo is a list of the ones before, and
/// a save keeps the look it started with while the user goes on.
/// </summary>
public sealed record Look
{
    /// <summary>A straight curve: every tone stays as it is.</summary>
    public static readonly IReadOnlyList<CurvePoint> Straight =
        [new(0, 0), new(64, 64), new(128, 128), new(192, 192), new(255, 255)];

    public static readonly Look Original = new();

    public int Exposure { get; init; }

    public int Contrast { get; init; }

    public int Highlights { get; init; }

    public int Shadows { get; init; }

    public int Warmth { get; init; }

    public int Saturation { get; init; }

    public int Vignette { get; init; }

    public int Grain { get; init; }

    public IReadOnlyList<CurvePoint> Curve { get; init; } = Straight;

    /// <summary>Looks to start from.</summary>
    public static readonly (string Name, Look Look)[] Ready =
    [
        ("Original", Original),
        ("Late sun", new() { Exposure = 6, Contrast = 14, Shadows = 18, Warmth = 55, Saturation = 18, Vignette = 25 }),
        ("Deep water", new() { Exposure = -14, Contrast = 22, Highlights = -20, Warmth = -35, Saturation = 25, Vignette = 35 }),
        ("Faded", new() { Contrast = -18, Saturation = -35, Warmth = 12, Grain = 18, Curve = [new(0, 38), new(64, 84), new(128, 136), new(192, 190), new(255, 236)] }),
        ("Silver", new() { Contrast = 24, Highlights = -12, Saturation = -100, Grain = 32, Vignette = 20 }),
    ];

    /// <summary>
    /// Moves a point of the curve. The first and last keep their place from left to right, and the others stay between
    /// the points next to them.
    /// </summary>
    public Look WithPoint(int index, int tone, int becomes)
    {
        var points = new List<CurvePoint>(Curve);
        tone = index == 0 ? 0
            : index == points.Count - 1 ? 255
            : Math.Clamp(tone, points[index - 1].In + 8, points[index + 1].In - 8);
        points[index] = new CurvePoint(tone, Math.Clamp(becomes, 0, 255));
        return this with { Curve = points };
    }

    /// <summary>The new value for each of the 256 tones: the light sliders first, then the curve.</summary>
    public byte[] Tones()
    {
        var curve = ToneCurve.Values(Curve);
        var tones = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var tone = i / 255.0 * Math.Pow(2, Exposure / 50.0);
            tone = 0.5 + (tone - 0.5) * (1 + Contrast / 100.0 * (Contrast > 0 ? 1.2 : 0.7));
            tone = Math.Clamp(tone, 0, 1);

            // Each reaches only its own end of the tones, and fades out towards the middle.
            tone += Shadows / 100.0 * 0.9 * tone * (1 - tone) * (1 - tone) * (1 - tone);
            tone += Highlights / 100.0 * 0.9 * tone * tone * tone * (1 - tone);
            tones[i] = curve[(int)(Math.Clamp(tone, 0, 1) * 255 + 0.5)];
        }

        return tones;
    }
}
