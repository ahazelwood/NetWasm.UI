# Live orders

Push invalidation with NwUi.ServerFunctions.Realtime: when one browser saves an order, the server tells the other
browsers which queries are out of date, and they load them again. See
[docs/data.md](../../docs/data.md#push-invalidation-from-the-server).

- `LiveOrders.Shared` — `IOrdersApi`: `ListAsync` and `GetAsync` (queries) and `SaveAsync` (a command with
  `[Invalidates]` and a version check that throws `ServerConflictException`).
- `LiveOrders.Client` — the browser app (`AddRealtime` and `AddServerInvalidation` in Program.cs). OrdersRoot.cs shows
  the order list, which refreshes by itself, and an edit form for order 1 that holds its value
  (`HoldRemoteChanges()`) and shows a notice when someone else changed the order.
- `LiveOrders.Server` — ASP.NET Core: `AddServerService`, `AddRealtime`, `AddServerInvalidation`, `MapServerFunctions`
  and `MapRealtime`.

```bash
dotnet run --project samples/LiveOrders/LiveOrders.Server
```

Open the page in two windows. Save order 2 in one: the list in the other updates. Change order 1 in one: the other's
list updates, but its form keeps the old status and shows the notice; saving there anyway is refused (409, the version
no longer matches) until it loads their version.
