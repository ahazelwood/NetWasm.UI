using System;
using System.Threading.Tasks;
using Site.Demos;

namespace Site.Generator;

/// <summary>The <see cref="IThreeJs"/> at build time. It is injected but never called: OnMount does not run on the server.</summary>
internal sealed class NoThreeJs : IThreeJs
{
    public Task LoadAsync() => throw NotInBrowser();

    public bool PrefersReducedMotion() => throw NotInBrowser();

    public ICube CreateCube(string selector, Action clicked) => throw NotInBrowser();

    private static NotSupportedException NotInBrowser() => new("There is no three.js at build time.");
}
