using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace Darkroom;

/// <summary>canvas.mjs. The sizes are 0, the photo as opened; 1, for the screen; and 2, for the looks.</summary>
internal static class CanvasJs
{
    private const string Module = "darkroom.canvas";

    [JSImport("openUrl", Module)]
    public static extern Task<bool> OpenUrl(string url);

    [JSImport("pick", Module)]
    public static extern void Pick();

    [JSImport("onPhoto", Module)]
    public static extern JSSubscription OnPhoto(Action<string> done);

    [JSImport("width", Module)]
    public static extern int Width(int size);

    [JSImport("height", Module)]
    public static extern int Height(int size);

    [JSImport("pixels", Module)]
    public static extern byte[] Pixels(int size, int row, int rows);

    [JSImport("draw", Module)]
    public static extern void Draw(string id, int size, int row, byte[] bytes);

    [JSImport("drawOriginal", Module)]
    public static extern void DrawOriginal(string id, int size);

    [JSImport("beginSave", Module)]
    public static extern void BeginSave();

    [JSImport("addToSave", Module)]
    public static extern void AddToSave(int row, byte[] bytes);

    [JSImport("cancelSave", Module)]
    public static extern void CancelSave();

    [JSImport("endSave", Module)]
    public static extern Task EndSave(string name);
}
