using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Darkroom.Contracts;
using NetWasm.UI.Reactive;
using NetWasm.UI.Workers;

namespace Darkroom;

/// <summary>The open photo, the look it is given, and the workers that edit it.</summary>
[Reactive]
public partial class PhotoDesk
{
    /// <summary>How many bars the histogram has for each color.</summary>
    public const int Bars = 64;

    private const int Full = 0, Screen = 1, Small = 2;

    // A strip of a save. Large enough to be worth sending to a worker, small enough that progress moves.
    private const int StripPixels = 500_000;

    private readonly IPhotoFilter filter;
    private readonly Stack<Look> before = new();
    private readonly Stack<Look> after = new();
    private byte[][] strips = [];
    private int photo;           // counts the photos opened: work for an earlier one is thrown away
    private bool changing;       // between the first move of a slider and letting go
    private bool drawing, drawAgain;
    private CancellationTokenSource? saving;

    public PhotoDesk(IPhotoFilter filter)
    {
        this.filter = filter;
        Current = Look.Original;
    }

    /// <summary>One worker per core, leaving one for the page. More than eight wait for memory, not for a core.</summary>
    public static int Workers => Math.Min(8, Worker.DefaultPoolSize);

    [Reactive("")] public partial string Name { get; set; }

    public partial int Width { get; set; }

    public partial int Height { get; set; }

    /// <summary>What went wrong, for the user; empty when nothing did.</summary>
    [Reactive("")] public partial string Problem { get; set; }

    /// <summary>How far a save is in percent; -1 when none is running.</summary>
    [Reactive(-1)] public partial int Saved { get; set; }

    /// <summary>The photo's tones after the edit: <see cref="Bars"/> counts each for red, green and blue.</summary>
    public partial IReadOnlyList<int>? Histogram { get; set; }

    public partial bool CanUndo { get; set; }

    public partial bool CanRedo { get; set; }

    public partial Look Current { get; private set; }

    /// <summary>Opens the photo the page comes with.</summary>
    public async Task OpenSampleAsync()
    {
        try
        {
            if (await CanvasJs.OpenUrl("karystos.jpg"))
            {
                Opened("karystos.jpg");
            }
        }
        catch (Exception)
        {
            Problem = "The sample photo could not be loaded. Open one of your own.";
        }
    }

    /// <summary>Starts on the photo canvas.mjs has just opened; an empty name says that it could not.</summary>
    public void Opened(string name)
    {
        if (name.Length == 0)
        {
            Problem = "That file is not a photo this browser can open. Try a JPEG or PNG.";
            return;
        }

        saving?.Cancel();
        photo++;
        Problem = "";
        Name = name;
        Width = CanvasJs.Width(Full);
        Height = CanvasJs.Height(Full);
        before.Clear();
        after.Clear();
        changing = false;
        Current = Look.Original;
        UpdateUndo();

        strips = new byte[Workers][];
        for (var i = 0; i < strips.Length; i++)
        {
            strips[i] = CanvasJs.Pixels(Screen, RowOf(i), RowOf(i + 1) - RowOf(i));
        }

        CanvasJs.DrawOriginal("before", Screen);
        _ = DrawAsync();
        _ = DrawLooksAsync();
    }

    /// <summary>Changes the look. Everything until <see cref="Done"/> is one step to undo.</summary>
    public void Change(Look look)
    {
        if (look == Current)
        {
            return;
        }

        if (!changing)
        {
            changing = true;
            before.Push(Current);
            after.Clear();
            UpdateUndo();
        }

        Current = look;
        _ = DrawAsync();
    }

    public void Done() => changing = false;

    /// <summary>Changes the look as one step.</summary>
    public void Set(Look look)
    {
        Done();
        Change(look);
        Done();
    }

    public void Undo() => Step(before, after);

    public void Redo() => Step(after, before);

    /// <summary>Edits the photo in its full size and gives it to the browser to save.</summary>
    public async Task SaveAsync()
    {
        if (saving is not null || Width == 0)
        {
            return;
        }

        var stop = saving = new CancellationTokenSource();
        var look = Current;
        var tones = look.Tones();
        int width = Width, height = Height, rows = Math.Max(1, StripPixels / width), next = 0, done = 0;
        Saved = 0;
        Problem = "";
        CanvasJs.BeginSave();

        // As many at a time as there are workers. Reading every strip first would hold the whole photo twice.
        async Task WorkAsync()
        {
            while (next < height)
            {
                var row = next;
                var count = Math.Min(rows, height - row);
                next += count;
                var edited = await ApplyAsync(CanvasJs.Pixels(Full, row, count), look, tones, width, height, row, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                CanvasJs.AddToSave(row, edited);
                done += count;
                Saved = (int)(100L * done / height);
            }
        }

        try
        {
            var work = new Task[Workers];
            for (var i = 0; i < work.Length; i++)
            {
                work[i] = WorkAsync();
            }

            await Task.WhenAll(work);
            await CanvasJs.EndSave(SaveName(Name));
        }
        catch (OperationCanceledException)
        {
            CanvasJs.CancelSave();
        }
        catch (Exception)
        {
            stop.Cancel();
            CanvasJs.CancelSave();
            Problem = "The photo could not be saved. Try a smaller one.";
        }

        saving = null;
        Saved = -1;
    }

    public void CancelSave() => saving?.Cancel();

    /// <summary>"holiday.png" is saved as "holiday-darkroom.jpg".</summary>
    internal static string SaveName(string name)
    {
        var dot = name.LastIndexOf('.');
        return (dot > 0 ? name.Substring(0, dot) : name) + "-darkroom.jpg";
    }

    private void Step(Stack<Look> from, Stack<Look> to)
    {
        if (from.Count == 0)
        {
            return;
        }

        changing = false;
        to.Push(Current);
        Current = from.Pop();
        UpdateUndo();
        _ = DrawAsync();
    }

    private void UpdateUndo()
    {
        CanUndo = before.Count > 0;
        CanRedo = after.Count > 0;
    }

    // One drawing at a time. A slider gives more looks than can be drawn: the ones in between are skipped, the last isn't.
    private async Task DrawAsync()
    {
        if (drawing)
        {
            drawAgain = true;
            return;
        }

        drawing = true;
        try
        {
            do
            {
                drawAgain = false;
                await DrawOnceAsync();
            }
            while (drawAgain);
        }
        catch (WorkerException)
        {
            Problem = "The photo could not be edited. Reload the page to try again.";
        }
        finally
        {
            drawing = false;
        }
    }

    private async Task DrawOnceAsync()
    {
        var mine = photo;
        var look = Current;
        var tones = look.Tones();
        int width = CanvasJs.Width(Screen), height = CanvasJs.Height(Screen);
        var work = new Task<byte[]>[strips.Length];
        var rows = new int[strips.Length];
        for (var i = 0; i < work.Length; i++)
        {
            rows[i] = RowOf(i);
            work[i] = ApplyAsync(strips[i], look, tones, width, height, rows[i], default);
        }

        var edited = await Task.WhenAll(work);
        if (mine != photo)
        {
            drawAgain = true;
            return;
        }

        // All together, or a fast slider would show strips of two looks.
        var bars = new int[3 * Bars];
        for (var i = 0; i < edited.Length; i++)
        {
            if (edited[i].Length > 0)
            {
                CanvasJs.Draw("after", Screen, rows[i], edited[i]);
                Count(edited[i], bars);
            }
        }

        Histogram = bars;
    }

    private async Task DrawLooksAsync()
    {
        var mine = photo;
        int width = CanvasJs.Width(Small), height = CanvasJs.Height(Small);
        var pixels = CanvasJs.Pixels(Small, 0, height);
        try
        {
            for (var i = 0; i < Look.Ready.Length; i++)
            {
                // On so small a picture full grain would look like snow.
                var ready = Look.Ready[i].Look;
                var look = ready with { Grain = ready.Grain / 3 };
                var edited = await ApplyAsync(pixels, look, look.Tones(), width, height, 0, default);
                if (mine != photo)
                {
                    return;
                }

                CanvasJs.Draw("look-" + i.ToString(), Small, 0, edited);
            }
        }
        catch (WorkerException)
        {
            // The photo itself goes through the same workers, and DrawAsync tells the user.
        }
    }

    private Task<byte[]> ApplyAsync(byte[] rgba, Look look, byte[] tones, int width, int height, int row, CancellationToken token) =>
        rgba.Length == 0
            ? Task.FromResult(rgba)   // a photo with fewer rows than there are workers
            : filter.ApplyAsync(rgba, tones, look.Warmth, look.Saturation, look.Vignette, look.Grain, width, height, row, token);

    private int RowOf(int strip) => (int)((long)CanvasJs.Height(Screen) * strip / strips.Length);

    // Every eighth pixel gives the same picture as all of them, in an eighth of the time.
    private static void Count(byte[] rgba, int[] bars)
    {
        for (var i = 0; i < rgba.Length; i += 32)
        {
            bars[rgba[i] / 4]++;
            bars[Bars + rgba[i + 1] / 4]++;
            bars[2 * Bars + rgba[i + 2] / 4]++;
        }
    }
}
