using System;
using LiveOrders.Shared;
using NetWasm.UI;
using NetWasm.UI.Data;
using NetWasm.UI.Reactive;
using NetWasm.UI.ServerFunctions;
using NetWasm.UI.ServerFunctions.Realtime;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace LiveOrders.Client;

/// <summary>
/// The order list and an edit form for order 1. When another browser saves an order, the server pushes an
/// invalidation: the list loads again and shows the change, while the form keeps what the user is editing and shows a
/// notice instead (<see cref="HeldQueryExtensions.HoldRemoteChanges{T}(Query{T})"/>).
/// </summary>
public sealed class OrdersRoot : Component
{
    private readonly Signal<string> status = new(string.Empty);
    private readonly Signal<string> result = new(string.Empty);
    private IOrdersApi api = null!;
    private Query<Order[]> orders = null!;
    private HeldQuery<Order?> order = null!;

    protected override Node Build()
    {
        api = Inject<IOrdersApi>();

        // Default (Apply): when someone saves, the list loads again; it shows the old rows until the new ones arrive.
        orders = api.ListQuery();

        // Hold: the form keeps the order it loaded. Another user's save sets Changed (and ChangedValue) instead.
        order = api.GetQuery(1).HoldRemoteChanges();

        // The draft follows the held order: when it first loads, after this app's own save, and after Accept().
        _ = new Effect(() => status.Value = order.Value?.Status ?? string.Empty);

        return Main(
            H1("Live orders"),
            Pre(Id("orders"), Text(() => orders.Value is { } list ? Format(list) : "Loading…")),
            H2("Order 1"),
            When(() => order.Changed, () => P(Class("notice"), Id("changed"),
                Text(() => "Someone else changed this order to \"" + order.ChangedValue?.Status + "\". "),
                Button(Id("reload"), OnClick(order.Accept), "Load their version"))),
            Label("Status ", Input(Id("status"), Spread(Bind(status)))),
            P("Version ", Span(Id("version"), Text(() => order.Value?.Version.ToString() ?? ""))),
            Button(Id("save"), OnClick(Save), "Save"),
            P(Id("result"), Text(() => result.Value)));
    }

    private async void Save()
    {
        if (order.Peek() is not { } current)
        {
            return;
        }

        try
        {
            // The version the form shows: if someone saved after it was loaded, the server answers 409.
            var saved = await api.SaveAsync(current.Id, status.Peek(), current.Version, default);
            result.Value = "Saved version " + saved.Version + ".";
        }
        catch (ServerConflictException e)
        {
            result.Value = "Conflict: " + e.Message;
        }
        catch (ServerFunctionException e)
        {
            result.Value = "Failed: " + e.Message;
        }
    }

    private static string Format(Order[] list)
    {
        var lines = new string[list.Length];
        for (var i = 0; i < list.Length; i++)
        {
            var o = list[i];
            lines[i] = "#" + o.Id + " " + o.Customer + ": " + o.Status + " (v" + o.Version + ")";
        }

        return string.Join("\n", lines);
    }
}
