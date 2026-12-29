using Darkroom;
using Darkroom.Filters;

namespace NetWasm.UI.Tests;

/// <summary>The parts of samples/Darkroom that are plain C#: the filter, the looks and the tone curve.</summary>
public class DarkroomTests
{
    private const int Width = 40, Height = 30;

    private static byte[] Photo()
    {
        var rgba = new byte[Width * Height * 4];
        new Random(1).NextBytes(rgba);
        return rgba;
    }

    private static byte[] Apply(byte[] photo, Look look, int firstRow = 0)
    {
        var rgba = (byte[])photo.Clone();
        var filter = new PhotoFilter(look.Tones(), look.Warmth, look.Saturation, look.Vignette, look.Grain, Width, Height);
        for (var row = 0; row < rgba.Length / (4 * Width); row++)
        {
            filter.Apply(rgba, row * 4 * Width, firstRow + row);
        }

        return rgba;
    }

    [Fact]
    public void The_original_look_changes_nothing()
    {
        var photo = Photo();
        Assert.Equal(photo, Apply(photo, Look.Original));
    }

    [Fact]
    public void Strips_edited_apart_give_the_same_photo_as_all_of_it_at_once()
    {
        var photo = Photo();
        foreach (var (name, look) in Look.Ready)
        {
            var whole = Apply(photo, look);
            var strips = new List<byte>();
            foreach (var (from, to) in new[] { (0, 7), (7, 8), (8, Height) })
            {
                strips.AddRange(Apply(photo[(from * 4 * Width)..(to * 4 * Width)], look, from));
            }

            Assert.True(whole.AsSpan().SequenceEqual(strips.ToArray()), name);
        }
    }

    [Fact]
    public void Without_saturation_every_pixel_is_grey_and_alpha_stays()
    {
        var photo = Photo();
        var edited = Apply(photo, Look.Original with { Saturation = -100 });
        for (var i = 0; i < edited.Length; i += 4)
        {
            Assert.Equal(edited[i], edited[i + 1]);
            Assert.Equal(edited[i], edited[i + 2]);
            Assert.Equal(photo[i + 3], edited[i + 3]);
        }
    }

    [Fact]
    public void A_vignette_darkens_the_corners_and_not_the_middle()
    {
        var white = new byte[Width * Height * 4];
        Array.Fill(white, (byte)255);
        var edited = Apply(white, Look.Original with { Vignette = 100 });
        Assert.InRange(edited[0], 0, 100);
        Assert.InRange(edited[(Height / 2 * Width + Width / 2) * 4], 250, 255);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    public void No_light_slider_turns_tones_around(int value)
    {
        foreach (var look in new[]
        {
            Look.Original with { Exposure = value }, Look.Original with { Contrast = value },
            Look.Original with { Highlights = value }, Look.Original with { Shadows = value },
        })
        {
            AssertRises(look.Tones());
        }
    }

    [Fact]
    public void The_curve_goes_through_its_points_and_never_overshoots()
    {
        CurvePoint[] steep = [new(0, 0), new(64, 10), new(128, 240), new(192, 245), new(255, 255)];
        var values = ToneCurve.Values(steep);
        foreach (var point in steep)
        {
            Assert.Equal(point.Out, values[point.In]);
        }

        AssertRises(values);
    }

    [Fact]
    public void A_straight_curve_keeps_every_tone()
    {
        var values = ToneCurve.Values(Look.Straight);
        for (var i = 0; i < 256; i++)
        {
            Assert.Equal(i, values[i]);
        }
    }

    [Fact]
    public void A_curve_point_stays_between_the_ones_next_to_it()
    {
        Assert.Equal(new CurvePoint(184, 255), Look.Original.WithPoint(2, 250, 300).Curve[2]);
        Assert.Equal(new CurvePoint(0, 20), Look.Original.WithPoint(0, 90, 20).Curve[0]);
        Assert.Equal(new CurvePoint(255, 0), Look.Original.WithPoint(4, 90, -5).Curve[4]);
        Assert.Equal(new CurvePoint(128, 128), Look.Straight[2]);
    }

    private static void AssertRises(byte[] tones)
    {
        for (var i = 1; i < tones.Length; i++)
        {
            Assert.True(tones[i] >= tones[i - 1], $"{tones[i - 1]} then {tones[i]} at {i}");
        }
    }
}
