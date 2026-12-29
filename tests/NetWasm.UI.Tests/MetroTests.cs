using Metro;
using Metro.Simulation;

namespace NetWasm.UI.Tests;

/// <summary>The parts of samples/Metro that are plain C#: the city, the timetable, the simulation and the clock's text.</summary>
public class MetroTests
{
    private const int Peak = 8 * 3600;

    private static int Station(string id) => City.FindStation(id)!.Index;

    private static Forecast Run(int days, params string[] closed)
    {
        var simulation = new DelaySimulation(closed.Select(Station).ToArray(), seed: 1);
        for (var i = 0; i < days; i++)
        {
            simulation.PlayDay();
        }

        return new Forecast(simulation.Result());
    }

    [Fact]
    public void Every_station_is_on_the_path_of_its_lines()
    {
        foreach (var line in City.Lines)
        {
            for (var i = 0; i < line.Stations.Count; i++)
            {
                var (x, y, _) = line.PointAt(line.StopAt[i]);
                Assert.Equal(line.Stations[i].X, x, 6);
                Assert.Equal(line.Stations[i].Y, y, 6);
                Assert.Contains(line, line.Stations[i].Lines);
            }
        }

        Assert.Equal(City.Stations.Count, City.Stations.Select(s => s.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_train_stands_at_each_station_and_never_goes_back(int direction)
    {
        foreach (var timetable in Timetable.All)
        {
            for (var stop = 0; stop < timetable.StopCount; stop++)
            {
                var at = timetable.Line.StopAt[direction == 0 ? stop : timetable.StopCount - 1 - stop];
                Assert.Equal(at, timetable.Distance(direction, timetable.Arrives(direction, stop)), 6);
                Assert.Equal(at, timetable.Distance(direction, timetable.Leaves(direction, stop)), 6);
            }

            var last = timetable.Distance(direction, 0);
            for (var second = 1; second <= timetable.Duration; second++)
            {
                var now = timetable.Distance(direction, second);
                Assert.True(direction == 0 ? now >= last - 1e-9 : now <= last + 1e-9, $"{timetable.Line.Name} at {second}");
                last = now;
            }
        }
    }

    [Fact]
    public void The_map_has_a_place_for_every_train_that_runs_at_once()
    {
        // ControlRoom.TrainsPerDirection.
        const int places = 14;
        foreach (var timetable in Timetable.All)
        {
            for (var time = Timetable.Open; time < Timetable.Close; time += 60)
            {
                var running = timetable.LastStart(time) - timetable.LastStart(time - timetable.Duration);
                Assert.InRange(running, 0, places);
            }
        }
    }

    [Fact]
    public void Last_start_finds_the_train_that_left_last()
    {
        var timetable = Timetable.All[0];
        Assert.Equal(-1, timetable.LastStart(Timetable.Open - 1));
        Assert.Equal(0, timetable.LastStart(Timetable.Open));
        Assert.Equal(timetable.Starts.Count - 1, timetable.LastStart(Timetable.Close));
    }

    [Fact]
    public void Trains_are_on_time_when_every_station_is_open()
    {
        var forecast = Run(200);
        for (var line = 0; line < City.Lines.Count; line++)
        {
            for (var slot = 0; slot < Forecast.Slots; slot++)
            {
                Assert.InRange(forecast.Typical(line, slot), 0, 29);
            }
        }
    }

    [Fact]
    public void Closing_an_interchange_makes_its_lines_late_in_the_peak_and_leaves_the_other_alone()
    {
        var forecast = Run(200, "central");
        var peak = Forecast.SlotOf(Peak);
        foreach (var line in City.Lines)
        {
            var late = forecast.Typical(line.Index, peak);
            if (line.Stations.Any(s => s.Id == "central"))
            {
                Assert.InRange(late, 30, 600);
                Assert.True(forecast.Bad(line.Index, peak) >= late);
                Assert.True(late >= forecast.Typical(line.Index, Forecast.SlotOf(12 * 3600)));
            }
            else
            {
                Assert.InRange(late, 0, 29);
            }
        }
    }

    [Fact]
    public void The_same_seed_plays_the_same_days()
    {
        int[] closed = [Station("mint")];
        var first = new DelaySimulation(closed, 7);
        var second = new DelaySimulation(closed, 7);
        for (var i = 0; i < 5; i++)
        {
            first.PlayDay();
            second.PlayDay();
        }

        Assert.Equal(first.Result(), second.Result());
        Assert.Equal(5, first.Days);
    }

    [Fact]
    public void Every_station_can_be_closed_at_once()
    {
        var forecast = Run(3, City.Stations.Select(s => s.Id).ToArray());
        Assert.Equal(3, forecast.Days);
    }

    [Theory]
    [InlineData("0812", 8 * 3600 + 12 * 60)]
    [InlineData("0500", 5 * 3600)]
    [InlineData("2359", 23 * 3600 + 59 * 60)]
    [InlineData("0459", null)]
    [InlineData("2400", null)]
    [InlineData("0870", null)]
    [InlineData("8:12", null)]
    [InlineData("812", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_address_time_is_read_only_when_the_metro_runs(string? text, int? expected) =>
        Assert.Equal(expected, Clock.Parse(text));

    [Fact]
    public void Times_and_lengths_are_written_as_text()
    {
        Assert.Equal("08:05", Clock.Text(8 * 3600 + 5 * 60 + 59));
        Assert.Equal("0805", Clock.Compact(8 * 3600 + 5 * 60));
        Assert.Equal("40 s", Clock.Length(40));
        Assert.Equal("2 min", Clock.Length(120));
        Assert.Equal("2 min 30 s", Clock.Length(150));
    }
}
