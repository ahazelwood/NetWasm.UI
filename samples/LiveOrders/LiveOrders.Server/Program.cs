using LiveOrders.Shared;
using NetWasm.UI;
using NetWasm.UI.Realtime;
using NetWasm.UI.ServerFunctions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddServerService<IOrdersApi, OrderStore>(o => o.AllowAnonymous());
// The realtime connection, and on it the invalidations: after a successful SaveAsync every other browser's ListAsync
// and GetAsync queries load again. A demo without sign-in; a real app calls RequireAuthorization() and, if it has
// tenants, PartitionBy(...) so that invalidations stay within a tenant.
builder.Services.AddRealtime(o => o.AllowAnonymous());
builder.Services.AddServerInvalidation();

var app = builder.Build();

app.MapServerFunctions();
app.MapRealtime();
app.MapNetWasmUI();

app.Run();
