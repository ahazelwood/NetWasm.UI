using System;
using System.Collections.Generic;

namespace Metro;

/// <summary>When a line's trains run. All times are seconds since midnight.</summary>
public sealed class Timetable
{
    public const int Open = 5 * 3600;
    public const int Close = 24 * 3600;

    /// <summary>How long a train stands at a station when nothing is wrong.</summary>
    public const int Stop = 35;

    private const double SecondsPerUnit = 1.8;

    private static Timetable[]? all;

    private readonly int[][] arrive = new int[2][];

    private Timetable(MetroLine line)
    {
        Line = line;
        var count = line.Stations.Count;
        for (var direction = 0; direction < 2; direction++)
        {
            var times = arrive[direction] = new int[count];
            for (var stop = 1; stop < count; stop++)
            {
                var length = Math.Abs(DistanceOf(direction, stop) - DistanceOf(direction, stop - 1));
                times[stop] = times[stop - 1] + (stop == 1 ? 0 : Stop) + (int)(length * SecondsPerUnit);
            }
        }

        var starts = new List<int>();
        for (var t = Open; t < Close; t += Headway(t))
        {
            starts.Add(t);
        }

        Starts = starts;
    }

    /// <summary>One timetable per line, in the order of <see cref="City.Lines"/>.</summary>
    public static IReadOnlyList<Timetable> All
    {
        get
        {
            if (all == null)
            {
                all = new Timetable[City.Lines.Count];
                for (var i = 0; i < all.Length; i++)
                {
                    all[i] = new Timetable(City.Lines[i]);
                }
            }

            return all;
        }
    }

    public MetroLine Line { get; }

    /// <summary>When trains leave the first station, in both directions.</summary>
    public IReadOnlyList<int> Starts { get; }

    public int StopCount => Line.Stations.Count;

    /// <summary>Seconds from the first station to the last; the same in both directions.</summary>
    public int Duration => arrive[0][StopCount - 1];

    /// <summary>How many people travel at a time of day, from 0 to about 1.</summary>
    public static double Load(double time)
    {
        var hour = time / 3600;
        return 0.12 + 0.8 * Peak(hour, 8, 1.2) + 0.7 * Peak(hour, 17.5, 1.5) + 0.3 * Peak(hour, 13, 3.3);
    }

    /// <summary>The station a train stops at, counted from where it starts. Direction 1 runs the line backwards.</summary>
    public Station StationAt(int direction, int stop) => Line.Stations[Order(direction, stop)];

    /// <summary>When a train reaches a stop, in seconds after its start.</summary>
    public int Arrives(int direction, int stop) => arrive[direction][stop];

    /// <summary>When a train leaves a stop, in seconds after its start.</summary>
    public int Leaves(int direction, int stop) => arrive[direction][stop] + (stop == 0 || stop == StopCount - 1 ? 0 : Stop);

    /// <summary>The last train that started at or before a time, or -1.</summary>
    public int LastStart(double time)
    {
        int low = 0, high = Starts.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Starts[middle] <= time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }

    /// <summary>How far along the line a train is, some seconds after its start.</summary>
    public double Distance(int direction, double elapsed)
    {
        var times = arrive[direction];
        for (var stop = 1; stop < times.Length; stop++)
        {
            if (elapsed >= times[stop] && stop < times.Length - 1)
            {
                continue;
            }

            var from = DistanceOf(direction, stop - 1);
            var to = DistanceOf(direction, stop);
            var left = Leaves(direction, stop - 1);
            var part = (elapsed - left) / (times[stop] - left);
            return part <= 0 ? from : part >= 1 ? to : from + (to - from) * Ease(part);
        }

        return DistanceOf(direction, 0);
    }

    private static int Headway(int time)
    {
        var peak = time >= 7 * 3600 && time < 9.5 * 3600 || time >= 16 * 3600 && time < 19 * 3600;
        return peak ? 150 : time >= 21 * 3600 ? 600 : 300;
    }

    private static double Peak(double hour, double at, double width) => Math.Exp(-((hour - at) / width) * ((hour - at) / width));

    // Trains gather speed and brake: a constant speed looks mechanical on the map.
    private static double Ease(double part) => part * part * (3 - 2 * part);

    private int Order(int direction, int stop) => direction == 0 ? stop : StopCount - 1 - stop;

    private double DistanceOf(int direction, int stop) => Line.StopAt[Order(direction, stop)];
}
