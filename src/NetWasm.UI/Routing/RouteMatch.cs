namespace NetWasm.UI.Routing;

/// <summary>A route shown now and the parameters it matched; see <see cref="Router.Match"/>.</summary>
public sealed class RouteMatch
{
    internal RouteMatch(Route route, RouteParams parameters)
    {
        Route = route;
        Params = parameters;
    }

    public Route Route { get; }

    public RouteParams Params { get; }
}
