using NetWasm.UI;
using NetWasm.UI.Realtime;
using Realtime.Shared;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRealtime(o => o
    // A demo without sign-in. A real app calls RequireAuthorization() and, if it has tenants, PartitionBy(...).
    .AllowAnonymous()
    // Browsers may publish ChatMessage to everyone, if it is short. Other types get 403.
    .AllowClientPublish<ChatMessage>(AudienceKinds.All, static (_, m) => m.Text.Length is > 0 and <= 200 && m.Name.Length <= 40));

var app = builder.Build();

// GET /_nwui/live (the event stream) and POST /_nwui/live/publish.
app.MapRealtime();

// The server publishes like any other code: inject IRealtimePublisher.
app.MapPost("/api/announce", static async (IRealtimePublisher realtime, HttpRequest request) =>
{
    var text = request.Query["text"].ToString();
    await realtime.PublishAsync(new Announcement(text.Length == 0 ? "Hello from the server" : text));
    return Results.NoContent();
});

app.MapNetWasmUI();

app.Run();