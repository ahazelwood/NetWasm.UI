using System;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Data;
using NetWasm.UI.Reactive;
using static NetWasm.UI.Html;

namespace NetWasm.UI.WasiRender;

/// <summary>One render's request (a service, so nothing about it is static): its user and how long its loads take.</summary>
public sealed class Visit(string user, int delayMs, bool ignoreCancellation = false)
{
    public string User { get; } = user;

    /// <summary>Suspends for the visit's delay (a real timer, so other renders run meanwhile) and returns a value of its user.</summary>
    public async Task<string> LoadAsync(string stage, CancellationToken cancellationToken)
    {
        await Task.Delay(delayMs, ignoreCancellation ? CancellationToken.None : cancellationToken);
        return User + "." + stage;
    }
}

/// <summary>The render-local value a component library would keep: the first user that read it in this render.</summary>
public sealed class Owner
{
    public string? User { get; set; }
}

/// <summary>
/// Every kind of per-render state, each under a key all renders share: a keyed resource and a query (both go into the
/// transfer state), a render-local value, and a child that mounts after the first load and loads again.
/// </summary>
internal sealed class VisitPage : Component
{
    internal static readonly RenderLocal<Owner> Local = new(static () => new Owner());

    private static readonly QueryKey ProfileKey = QueryKey.Create("profile.v1");

    private static readonly QueryTransfer<string> Transfer = new("p1", static s => s, static s => s);

    protected override Node Build()
    {
        var visit = Inject<Visit>();
        var owner = Local.Value;
        owner.User ??= visit.User;
        var io = Resource.Create("io", ct => visit.LoadAsync("io", ct), static s => s, static s => s);
        var profile = Query.Create(new QueryRequest<string>(ProfileKey, ct => visit.LoadAsync("query", ct)) { Transfer = Transfer });
        return Section(
            P(Class("user"), visit.User),
            P(Class("local"), owner.User ?? ""),
            P(Class("io"), Text(() => io.Value ?? "")),
            P(Class("query"), Text(() => profile.Value ?? "")),
            When(() => io.Value is not null, () => Div(new Child().Render()), () => P("Loading")));
    }
}

internal sealed class Child : Component
{
    protected override Node Build()
    {
        var visit = Inject<Visit>();
        var child = Resource.Create("child", ct => visit.LoadAsync("child", ct), static s => s, static s => s);
        return Div(
            P(Class("after"), VisitPage.Local.Value.User ?? ""),
            P(Class("child"), Text(() => child.Value ?? "")));
    }
}
