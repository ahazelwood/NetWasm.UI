using System;
using System.Collections.Generic;

namespace Metro;

/// <summary>A station and where its name goes on the map.</summary>
public sealed class Station
{
    internal Station(int index, string id, string name, int x, int y, int labelX, int labelY, string anchor, double crowd)
    {
        Index = index;
        Id = id;
        Name = name;
        X = x;
        Y = y;
        LabelX = x + labelX;
        LabelY = y + labelY;
        Anchor = anchor;
        Crowd = crowd;
    }

    /// <summary>Its place in <see cref="City.Stations"/>.</summary>
    public int Index { get; }

    /// <summary>The name in the page's address.</summary>
    public string Id { get; }

    public string Name { get; }

    public int X { get; }

    public int Y { get; }

    public int LabelX { get; }

    public int LabelY { get; }

    /// <summary>The label's <c>text-anchor</c>.</summary>
    public string Anchor { get; }

    /// <summary>How busy it is; 1 is an ordinary station.</summary>
    public double Crowd { get; }

    /// <summary>The lines that stop here.</summary>
    public List<MetroLine> Lines { get; } = new List<MetroLine>();

    public bool IsInterchange => Lines.Count > 1;
}

/// <summary>A line: its stations in order and the path between them on the map.</summary>
public sealed class MetroLine
{
    private readonly double[] at; // the distance of each point from the line's start

    internal MetroLine(int index, string id, string name, IReadOnlyList<(int X, int Y, Station? Station)> points)
    {
        Index = index;
        Id = id;
        Name = name;
        Points = points;
        at = new double[points.Count];
        var stations = new List<Station>();
        var stops = new List<double>();
        var path = "";
        for (var i = 0; i < points.Count; i++)
        {
            var (x, y, station) = points[i];
            if (i > 0)
            {
                double dx = x - points[i - 1].X, dy = y - points[i - 1].Y;
                at[i] = at[i - 1] + Math.Sqrt(dx * dx + dy * dy);
            }

            path += (i == 0 ? "M" : " L") + x.ToString() + " " + y.ToString();
            if (station != null)
            {
                station.Lines.Add(this);
                stations.Add(station);
                stops.Add(at[i]);
            }
        }

        Stations = stations;
        StopAt = stops;
        Path = path;
    }

    public int Index { get; }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<Station> Stations { get; }

    /// <summary>The line as an SVG path.</summary>
    public string Path { get; }

    /// <summary>How far each station is from the line's start, in map units.</summary>
    public IReadOnlyList<double> StopAt { get; }

    private IReadOnlyList<(int X, int Y, Station? Station)> Points { get; }

    /// <summary>The point at a distance from the line's start, and the direction of the line there in degrees.</summary>
    public (double X, double Y, double Angle) PointAt(double distance)
    {
        var i = 1;
        while (i < at.Length - 1 && at[i] < distance)
        {
            i++;
        }

        var (x0, y0, _) = Points[i - 1];
        var (x1, y1, _) = Points[i];
        var part = (distance - at[i - 1]) / (at[i] - at[i - 1]);
        part = part < 0 ? 0 : part > 1 ? 1 : part;
        return (x0 + (x1 - x0) * part, y0 + (y1 - y0) * part, Math.Atan2(y1 - y0, x1 - x0) * 180 / Math.PI);
    }
}

/// <summary>Tidewater, a made-up city, and its metro.</summary>
public static class City
{
    /// <summary>The size of the map.</summary>
    public const int Width = 690, Height = 325;

    static City()
    {
        var lighthouse = Add("lighthouse", "Lighthouse", 40, 80, 0, 24, "middle", 0.7);
        var oldHarbour = Add("old-harbour", "Old Harbour", 110, 80, 13, -11, "start", 1.3);
        var central = Add("central", "Central", 340, 170, 14, 22, "start", 1.5);
        var mint = Add("mint", "Mint", 405, 170, 0, -13, "middle", 0.9);
        var exchange = Add("exchange", "Exchange", 470, 170, 14, 18, "start", 1.4);
        var gardens = Add("gardens", "Gardens", 540, 100, 4, 24, "start", 0.8);
        var airport = Add("airport", "Airport", 640, 100, 0, 24, "middle", 1.1);
        var saltworks = Add("saltworks", "Saltworks", 60, 270, 0, 24, "middle", 0.7);
        var foundry = Add("foundry", "Foundry", 170, 270, 6, -13, "start", 1.2);
        var kilnRoad = Add("kiln-road", "Kiln Road", 240, 270, 14, 4, "start", 0.9);
        var museum = Add("museum", "Museum", 340, 105, 14, 4, "start", 1.0);
        var northgate = Add("northgate", "Northgate", 470, 40, 12, 22, "start", 1.3);
        var university = Add("university", "University", 600, 40, 0, 24, "middle", 1.2);
        var cliffside = Add("cliffside", "Cliffside", 110, 30, 14, 4, "start", 0.6);
        var weir = Add("weir", "Weir", 110, 150, 14, 4, "start", 0.7);
        var stadium = Add("stadium", "Stadium", 300, 290, 0, 24, "middle", 1.0);
        var docklands = Add("docklands", "Docklands", 420, 290, 8, 20, "start", 0.9);

        Lines = new[]
        {
            new MetroLine(0, "harbour", "Harbour line", new (int, int, Station?)[]
            {
                (40, 80, lighthouse), (110, 80, oldHarbour), (190, 80, null), (280, 170, null), (340, 170, central),
                (405, 170, mint), (470, 170, exchange), (540, 100, gardens), (640, 100, airport),
            }),
            new MetroLine(1, "university", "University line", new (int, int, Station?)[]
            {
                (60, 270, saltworks), (170, 270, foundry), (240, 270, kilnRoad), (340, 170, central), (340, 105, museum),
                (340, 70, null), (370, 40, null), (470, 40, northgate), (600, 40, university),
            }),
            new MetroLine(2, "cross-city", "Cross-city line", new (int, int, Station?)[]
            {
                (110, 30, cliffside), (110, 80, oldHarbour), (110, 150, weir), (110, 210, null), (170, 270, foundry),
                (190, 290, null), (300, 290, stadium), (420, 290, docklands), (470, 240, null), (470, 170, exchange),
                (470, 40, northgate),
            }),
        };
    }

    public static List<Station> Stations { get; } = new List<Station>();

    public static IReadOnlyList<MetroLine> Lines { get; }

    public static Station? FindStation(string? id) => Stations.Find(s => s.Id == id);

    private static Station Add(string id, string name, int x, int y, int labelX, int labelY, string anchor, double crowd)
    {
        var station = new Station(Stations.Count, id, name, x, y, labelX, labelY, anchor, crowd);
        Stations.Add(station);
        return station;
    }
}
