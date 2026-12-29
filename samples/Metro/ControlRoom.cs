using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Workers;

namespace Metro;

/// <summary>A place on the map for one running train. A train that has arrived gives its place to a later one.</summary>
[Reactive]
public partial class Train
{
    public Train(MetroLine line) => Line = line;

    public MetroLine Line { get; }

    public partial bool Running { get; set; }

    /// <summary>The SVG <c>transform</c> that puts it on the line.</summary>
    [Reactive("")] public partial string Place { get; set; }
}

/// <summary>The next train to a destination.</summary>
public sealed record Departure(MetroLine Line, string To, int Due, int Late, int Trip);

/// <summary>
/// What the page shows: the time, the chosen station, what is closed and the forecast. Every part of the page reads what
/// it needs from here and updates only when that changes: a frame moves trains, a new minute redraws the board.
/// </summary>
[Reactive]
public partial class ControlRoom
{
    private const int TrainsPerDirection = 14;
    private const int ForecastDays = 1000;

    // One second on the page is a minute in the city.
    private const double Speed = 60;

    // Delays under half a minute don't count as delays, as on a real metro.
    private const int OnTime = 30;

    private readonly IDelayForecast simulation;
    private CancellationTokenSource? running;
    private double skipped;
    private string? address;

    public ControlRoom(IDelayForecast simulation)
    {
        this.simulation = simulation;
        Selected = City.FindStation("central")!;
        Time = 8 * 3600 + 12 * 60;
        var trains = new List<Train>();
        foreach (var line in City.Lines)
        {
            for (var i = 0; i < 2 * TrainsPerDirection; i++)
            {
                trains.Add(new Train(line));
            }
        }

        Trains = trains;
    }

    /// <summary>Every place for a train: per line, first those of direction 0 and then those of direction 1.</summary>
    public IReadOnlyList<Train> Trains { get; }

    /// <summary>For people who asked for less motion: trains move once a minute instead of on every frame.</summary>
    public bool Calm { get; set; }

    /// <summary>Seconds since midnight.</summary>
    public partial double Time { get; set; }

    public partial bool Playing { get; set; }

    public partial bool ShowList { get; set; }

    public partial Station Selected { get; set; }

    public partial SignalList<Station> Closed { get; }

    /// <summary>The forecast for the closed stations; null while none is closed or the first numbers are on their way.</summary>
    public partial Forecast? Delays { get; set; }

    public partial bool Forecasting { get; set; }

    public partial bool ForecastFailed { get; set; }

    /// <summary>The time in whole minutes: what reads this runs once a minute, not on every frame.</summary>
    [Computed] public partial int Minute { get; }

    [Computed] public partial IReadOnlyList<Departure> Board { get; }

    /// <summary>One sentence about the whole network, also read out by screen readers.</summary>
    [Computed] public partial string Status { get; }

    private int ComputeMinute() => (int)(Time / 60);

    public void Tick(double milliseconds)
    {
        skipped += milliseconds * Speed / 1000;
        if (Calm && skipped < 60)
        {
            return;
        }

        var time = Time + skipped;
        skipped = 0;
        if (time >= Timetable.Close)
        {
            time = Timetable.Close - 60;
            Playing = false;
        }

        Time = time;
    }

    /// <summary>Moves every train to where it is now.</summary>
    public void MoveTrains()
    {
        var now = Time;
        var place = 0;
        foreach (var timetable in Timetable.All)
        {
            // A late train is where it should have been a while ago.
            var shown = now - (Delays?.At(timetable.Line.Index, now) ?? 0);
            for (var direction = 0; direction < 2; direction++, place += TrainsPerDirection)
            {
                var last = timetable.LastStart(shown);
                for (var i = 0; i < TrainsPerDirection; i++)
                {
                    // The newest trips, each in the place its number gives it, so a train keeps its place all the way.
                    var trip = last - i;
                    var train = Trains[place + (trip % TrainsPerDirection + TrainsPerDirection) % TrainsPerDirection];
                    var elapsed = trip < 0 ? double.MaxValue : shown - timetable.Starts[trip];
                    var running = elapsed < timetable.Duration;
                    train.Running = running;
                    if (running)
                    {
                        train.Place = PlaceOf(timetable.Line, timetable.Distance(direction, elapsed));
                    }
                }
            }
        }
    }

    public bool IsClosed(Station station) => Closed.Contains(station);

    public void Select(Station station)
    {
        Selected = station;
        Share();
    }

    public void SetTime(double time)
    {
        Time = time < Timetable.Open ? Timetable.Open : time > Timetable.Close - 60 ? Timetable.Close - 60 : time;
        skipped = 0;
    }

    public void PlayOrPause()
    {
        Playing = !Playing;
        Share(replace: true);
    }

    public void Show(bool list)
    {
        ShowList = list;
        Share();
    }

    public void OpenOrClose(Station station)
    {
        if (!Closed.Remove(station))
        {
            Closed.Add(station);
        }

        _ = ForecastAsync();
        Share();
    }

    public void OpenAll()
    {
        Closed.Clear();
        _ = ForecastAsync();
        Share();
    }

    /// <summary>Puts what is shown in the page's address, so a link or the Back button brings it back.</summary>
    public void Share(bool replace = false)
    {
        string? closed = null;
        foreach (var station in Closed)
        {
            closed = closed is null ? station.Id : closed + "." + station.Id;
        }

        // Kept, so that reading the address back doesn't set the clock to the start of the minute.
        address = Clock.Compact(Time);
        Router.Current!.Navigate("/", [("station", Selected.Id), ("at", address), ("closed", closed), ("view", ShowList ? "list" : null)], replace);
    }

    /// <summary>Shows what an address says. Anything it leaves out or gets wrong stays as it is.</summary>
    public void Load(RouteQuery query)
    {
        ShowList = query["view"] == "list";
        Selected = City.FindStation(query["station"]) ?? Selected;
        string? at = query["at"];
        if (at != address && Clock.Parse(at) is { } time)
        {
            SetTime(time);
        }

        address = at;
        var closed = new List<Station>();
        foreach (var id in ((string?)query["closed"] ?? "").Split('.'))
        {
            if (City.FindStation(id) is { } station && !closed.Contains(station))
            {
                closed.Add(station);
            }
        }

        if (!Same(closed))
        {
            Closed.Clear();
            foreach (var station in closed)
            {
                Closed.Add(station);
            }

            _ = ForecastAsync();
        }
    }

    /// <summary>What to expect on a line for the rest of the day.</summary>
    public string Outlook(MetroLine line)
    {
        if (Closed.Count == 0)
        {
            return "On time";
        }

        if (Delays is not { } delays)
        {
            return ForecastFailed ? "No forecast" : "Working out the delays…";
        }

        int typical = 0, bad = 0, until = -1;
        for (var slot = Forecast.SlotOf(Minute * 60); slot < Forecast.Slots; slot++)
        {
            typical = Math.Max(typical, delays.Typical(line.Index, slot));
            bad = Math.Max(bad, delays.Bad(line.Index, slot));
            if (delays.Typical(line.Index, slot) >= OnTime)
            {
                until = slot;
            }
        }

        if (until < 0)
        {
            return bad < OnTime ? "On time" : "On time on most days, up to " + Clock.Length(bad) + " late on a bad one";
        }

        var end = until == Forecast.Slots - 1 ? "" : " until about " + Clock.Text(Timetable.Open + (until + 1) * Forecast.Slot);
        return "Up to " + Clock.Length(typical) + " late" + end + ", " + Clock.Length(bad) + " on a bad day";
    }

    private string ComputeStatus()
    {
        if (Closed.Count == 0)
        {
            return "All stations are open and trains are on time.";
        }

        var names = "";
        for (var i = 0; i < Closed.Count; i++)
        {
            names += (i == 0 ? "" : i == Closed.Count - 1 ? " and " : ", ") + Closed[i].Name;
        }

        return names + (Closed.Count == 1 ? " is closed. " : " are closed. ") +
            (ForecastFailed ? "The forecast could not run. Reload the page to try again."
                : Forecasting ? "Working out the delays."
                : "The delays are worked out.");
    }

    private IReadOnlyList<Departure> ComputeBoard()
    {
        var station = Selected;
        var now = Minute * 60;
        var board = new List<Departure>();
        if (IsClosed(station))
        {
            return board;
        }

        foreach (var line in station.Lines)
        {
            var timetable = Timetable.All[line.Index];
            for (var direction = 0; direction < 2; direction++)
            {
                var stop = StopOf(timetable, direction, station);
                if (stop == timetable.StopCount - 1)
                {
                    continue;   // the train ends here
                }

                var late = (int)(Delays?.At(line.Index, now) ?? 0);
                var leaves = timetable.Leaves(direction, stop) + late;
                var trip = timetable.LastStart(now - leaves - 1) + 1;
                for (var i = trip; i < timetable.Starts.Count && i < trip + 3; i++)
                {
                    var to = timetable.StationAt(direction, timetable.StopCount - 1).Name;
                    board.Add(new Departure(line, to, timetable.Starts[i] + leaves - now, late, 2 * i + direction));
                }
            }
        }

        board.Sort((a, b) => a.Due.CompareTo(b.Due));
        if (board.Count > 5)
        {
            board.RemoveRange(5, board.Count - 5);
        }

        return board;
    }

    private async Task ForecastAsync()
    {
        running?.Cancel();
        running = null;
        ForecastFailed = false;
        Forecasting = Closed.Count > 0;
        if (Closed.Count == 0)
        {
            Delays = null;
            return;
        }

        var mine = running = new CancellationTokenSource();
        var closed = new int[Closed.Count];
        for (var i = 0; i < closed.Length; i++)
        {
            closed[i] = Closed[i].Index;
        }

        try
        {
            // The old forecast stays until the first numbers of the new one, so trains don't jump back and forth.
            await foreach (var numbers in simulation.RunAsync(closed, ForecastDays, 1, mine.Token))
            {
                if (running != mine)
                {
                    return;
                }

                Delays = new Forecast(numbers);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (WorkerException)
        {
            if (running == mine)
            {
                Delays = null;
                ForecastFailed = true;
            }
        }

        if (running == mine)
        {
            Forecasting = false;
        }
    }

    private bool Same(List<Station> stations)
    {
        if (stations.Count != Closed.Count)
        {
            return false;
        }

        foreach (var station in stations)
        {
            if (!Closed.Contains(station))
            {
                return false;
            }
        }

        return true;
    }

    private static int StopOf(Timetable timetable, int direction, Station station)
    {
        var stop = 0;
        while (timetable.StationAt(direction, stop) != station)
        {
            stop++;
        }

        return stop;
    }

    private static string PlaceOf(MetroLine line, double distance)
    {
        var (x, y, angle) = line.PointAt(distance);
        return "translate(" + Tenths(x) + " " + Tenths(y) + ") rotate(" + ((int)angle).ToString() + ")";
    }

    // One decimal is a third of a pixel on a large screen. Every point of the map is positive.
    private static string Tenths(double value)
    {
        var tenths = (int)(value * 10 + 0.5);
        return (tenths / 10).ToString() + "." + (tenths % 10).ToString();
    }
}
