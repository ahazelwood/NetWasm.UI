namespace Metro;

/// <summary>
/// How late trains are, per line and half hour. It crosses from the worker as one array of numbers: the days played, then
/// a typical and a bad delay for each half hour of each line.
/// </summary>
public sealed class Forecast
{
    public const int Slot = 1800;
    public const int Slots = (Timetable.Close - Timetable.Open) / Slot;

    private readonly int[] data;

    public Forecast(int[] data) => this.data = data;

    public int Days => data[0];

    /// <summary>The length of the array for a number of lines.</summary>
    public static int Size(int lines) => 1 + 2 * Slots * lines;

    /// <summary>Where a value is in the array.</summary>
    public static int IndexOf(int line, int slot, bool bad) => 1 + 2 * (line * Slots + slot) + (bad ? 1 : 0);

    public static int SlotOf(int time)
    {
        var slot = (time - Timetable.Open) / Slot;
        return slot < 0 ? 0 : slot >= Slots ? Slots - 1 : slot;
    }

    /// <summary>How late a train gets on its way, in seconds: half of the trains stay under this.</summary>
    public int Typical(int line, int slot) => data[IndexOf(line, slot, false)];

    /// <summary>The same for a bad day: nine in ten trains stay under this.</summary>
    public int Bad(int line, int slot) => data[IndexOf(line, slot, true)];

    /// <summary>The typical delay at a time, without jumps between one half hour and the next.</summary>
    public double At(int line, double time)
    {
        var place = (time - Timetable.Open) / Slot - 0.5;
        var slot = place <= 0 ? 0 : place >= Slots - 1 ? Slots - 1 : (int)place;
        var next = slot + 1 < Slots ? slot + 1 : slot;
        var part = place - slot;
        part = part < 0 ? 0 : part > 1 ? 1 : part;
        return Typical(line, slot) + (Typical(line, next) - Typical(line, slot)) * part;
    }
}
