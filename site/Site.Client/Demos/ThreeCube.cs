using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using Site.Demos;

namespace Site.Client.Demos;

/// <summary>The [JSImport] declarations for three-cube.mjs, registered as module "demo.three" in the .csproj.</summary>
internal static class ThreeCubeJs
{
    private const string Module = "demo.three";

    [JSImport("load", Module)]
    public static extern Task Load();

    [JSImport("prefersReducedMotion", Module)]
    public static extern bool PrefersReducedMotion();

    [JSImport("create", Module)]
    public static extern JSObject Create(string selector);

    [JSImport("setColor", Module)]
    public static extern void SetColor(JSObject cube, string color);

    [JSImport("setSpeed", Module)]
    public static extern void SetSpeed(JSObject cube, int speed);

    [JSImport("onClick", Module)]
    public static extern JSSubscription OnClick(JSObject cube, Action handler);

    [JSImport("destroy", Module)]
    public static extern void Destroy(JSObject cube);
}

/// <summary>Owns the JS object and the callback, and releases both.</summary>
internal sealed class ThreeCube : ICube
{
    private readonly JSObject cube;
    private readonly JSSubscription clicks;

    public ThreeCube(string selector, Action clicked)
    {
        cube = ThreeCubeJs.Create(selector);
        clicks = ThreeCubeJs.OnClick(cube, clicked);
    }

    public void SetColor(string color) => ThreeCubeJs.SetColor(cube, color);

    public void SetSpeed(int speed) => ThreeCubeJs.SetSpeed(cube, speed);

    public void Dispose()
    {
        clicks.Dispose();
        ThreeCubeJs.Destroy(cube);
        cube.Dispose();
    }
}

internal sealed class ThreeJs : IThreeJs
{
    public Task LoadAsync() => ThreeCubeJs.Load();

    public bool PrefersReducedMotion() => ThreeCubeJs.PrefersReducedMotion();

    public ICube CreateCube(string selector, Action clicked) => new ThreeCube(selector, clicked);
}
