using System;

namespace Metro.Simulation;

/// <summary>
/// Plays days on the metro with some stations closed. A closed station sends its passengers to the stations next to it, so
/// trains stand there longer; a late train finds more people waiting and gets later; and no train enters a station before
/// the one ahead has left. Every day has other crowds, so many days show what is typical and what a bad day looks like.
/// </summary>
public sealed class DelaySimulation
{
    // Delays are counted in steps of 10 seconds, up to 20 minutes. Counting keeps memory the same for any number of days.
    private const int Step = 10;
    private const int Steps = 120;

    private const int Apart = 60;         // the least time between two trains at a station
    private const int PassClosed = 90;    // trains crawl past the platforms of a closed station
    private const int LongestStop = 150;  // then the doors close, whoever is still on the platform
    private const double Diverted = 1.6;  // what each station next to a closed one gets of its crowd; above 1, as people there take longer

    private readonly bool[] closed;
    private readonly Track[] tracks = new Track[2 * City.Lines.Count];
    private readonly int[] counts;
    private readonly int[] totals;
    private uint random;

    public DelaySimulation(int[] closedStations, int seed)
    {
        random = (uint)seed * 2654435761u | 1;
        closed = new bool[City.Stations.Count];
        foreach (var station in closedStations)
        {
            if (station >= 0 && station < closed.Length)
            {
                closed[station] = true;
            }
        }

        for (var i = 0; i < tracks.Length; i++)
        {
            tracks[i] = new Track(Timetable.All[i / 2], i % 2, closed, Crowds(Timetable.All[i / 2], i % 2));
        }

        counts = new int[City.Lines.Count * Forecast.Slots * Steps];
        totals = new int[City.Lines.Count * Forecast.Slots];
    }

    public int Days { get; private set; }

    /// <summary>Plays one more day.</summary>
    public void PlayDay()
    {
        var day = 0.7 + 0.75 * Next();
        foreach (var track in tracks)
        {
            Play(track, day);
        }

        Days++;
    }

    /// <summary>What the days so far say, as the numbers of a <see cref="Forecast"/>.</summary>
    public int[] Result()
    {
        var result = new int[Forecast.Size(City.Lines.Count)];
        result[0] = Days;
        for (var line = 0; line < City.Lines.Count; line++)
        {
            for (var slot = 0; slot < Forecast.Slots; slot++)
            {
                result[Forecast.IndexOf(line, slot, false)] = DelayOf(line, slot, 0.5);
                result[Forecast.IndexOf(line, slot, true)] = DelayOf(line, slot, 0.9);
            }
        }

        return result;
    }

    private void Play(Track track, double day)
    {
        int[] leaves = track.Leaves, travel = track.Travel, starts = track.Starts;
        var people = track.Crowd;
        var lastLeft = new double[leaves.Length];
        for (var stop = 0; stop < lastLeft.Length; stop++)
        {
            lastLeft[stop] = Timetable.Open + leaves[stop] - 300;
        }

        for (var train = 0; train < starts.Length; train++)
        {
            var start = starts[train];
            double time = start;
            double worst = 0;
            var worstAt = start;
            var load = track.Load[train] * day * (0.85 + 0.3 * Next());
            for (var stop = 0; stop < lastLeft.Length; stop++)
            {
                time = Math.Max(time + travel[stop], lastLeft[stop] + Apart);
                if (track.Closed[stop])
                {
                    time += PassClosed;
                }
                else if (stop > 0 && stop < lastLeft.Length - 1)
                {
                    // A full platform slows itself down, so the time grows faster than the crowd.
                    var waiting = 0.09 * people[stop] * load * (time - lastLeft[stop]);
                    time += Math.Min(LongestStop, 14 + waiting + waiting * waiting / 25);
                }

                // Early trains wait for their time.
                var planned = start + leaves[stop];
                time = Math.Max(time, planned);
                lastLeft[stop] = time;
                if (time - planned > worst)
                {
                    worst = time - planned;
                    worstAt = planned;
                }
            }

            // Once per train, at its worst: counting every stop would hide the delay behind the stops before the closure.
            Count(track.Line, worstAt, worst);
        }
    }

    private void Count(int line, int planned, double late)
    {
        var group = line * Forecast.Slots + Forecast.SlotOf(planned);
        counts[group * Steps + Math.Min(Steps - 1, (int)(late / Step))]++;
        totals[group]++;
    }

    private int DelayOf(int line, int slot, double part)
    {
        var group = line * Forecast.Slots + slot;
        var left = totals[group] * part;
        for (var step = 0; step < Steps; step++)
        {
            left -= counts[group * Steps + step];
            if (left <= 0)
            {
                return step * Step;
            }
        }

        return Steps * Step;
    }

    private double[] Crowds(Timetable timetable, int direction)
    {
        var people = new double[timetable.StopCount];
        for (var stop = 0; stop < people.Length; stop++)
        {
            people[stop] += timetable.StationAt(direction, stop).Crowd;
        }

        for (var stop = 0; stop < people.Length; stop++)
        {
            var station = timetable.StationAt(direction, stop);
            if (closed[station.Index])
            {
                Divert(people, stop - 1, station.Crowd);
                Divert(people, stop + 1, station.Crowd);
            }
        }

        return people;
    }

    private static void Divert(double[] people, int stop, double crowd)
    {
        if (stop >= 0 && stop < people.Length)
        {
            people[stop] += crowd * Diverted;
        }
    }

    /// <summary>
    /// One direction of a line with all that stays the same from day to day. A forecast passes a stop tens of millions of
    /// times, so nothing is looked up or worked out again there.
    /// </summary>
    private sealed class Track
    {
        public Track(Timetable timetable, int direction, bool[] closed, double[] crowd)
        {
            Line = timetable.Line.Index;
            Crowd = crowd;
            Leaves = new int[crowd.Length];
            Travel = new int[crowd.Length];
            Closed = new bool[crowd.Length];
            for (var stop = 0; stop < crowd.Length; stop++)
            {
                Leaves[stop] = timetable.Leaves(direction, stop);
                Travel[stop] = stop == 0 ? 0 : timetable.Arrives(direction, stop) - Leaves[stop - 1];
                Closed[stop] = closed[timetable.StationAt(direction, stop).Index];
            }

            Starts = new int[timetable.Starts.Count];
            Load = new double[Starts.Length];
            for (var train = 0; train < Starts.Length; train++)
            {
                Starts[train] = timetable.Starts[train];
                Load[train] = Timetable.Load(Starts[train]);
            }
        }

        public int Line { get; }

        /// <summary>Per stop: when a train leaves it, in seconds after its start.</summary>
        public int[] Leaves { get; }

        /// <summary>Per stop: the seconds from the stop before.</summary>
        public int[] Travel { get; }

        public bool[] Closed { get; }

        public double[] Crowd { get; }

        /// <summary>Per train: when it starts, and how many people travel then.</summary>
        public int[] Starts { get; }

        public double[] Load { get; }
    }

    // Xorshift: the same days for the same seed, so a forecast can be repeated.
    private double Next()
    {
        random ^= random << 13;
        random ^= random >> 17;
        random ^= random << 5;
        return random / 4294967296.0;
    }
}
