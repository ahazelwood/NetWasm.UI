using System;
using System.Threading.Tasks;

namespace Site.Demos;

/// <summary>
/// The three.js calls of <c>JsInteropDemo</c>. The site also renders its pages at build time, where there is no
/// JavaScript, so the [JSImport]s are in the browser project (Site.Client/Demos/ThreeCube.cs) behind this interface.
/// </summary>
public interface IThreeJs
{
    /// <summary>Downloads three.js, the first time.</summary>
    Task LoadAsync();

    /// <summary>The user asked the system for less motion.</summary>
    bool PrefersReducedMotion();

    /// <summary>Creates a scene with a cube in the element that matches <paramref name="selector"/>.</summary>
    ICube CreateCube(string selector, Action clicked);
}

/// <summary>A cube in a three.js scene. Disposing it stops the scene and frees its GPU memory.</summary>
public interface ICube : IDisposable
{
    void SetColor(string color);

    void SetSpeed(int speed);
}
