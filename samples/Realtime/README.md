# Realtime

A chat over NwUi.Realtime: the server and the browsers publish events, and components subscribe to them with
`EventChannel<T>` as they do to local events. See [docs/realtime.md](../../docs/realtime.md).

- `Realtime.Shared` — the event types (`ChatMessage`, `Announcement`): plain records that implement `IRealtimeEvent`.
- `Realtime.Client` — the browser app (`AddRealtime` in Program.cs, the chat in ChatRoot.cs).
- `Realtime.Server` — ASP.NET Core: `AddRealtime` with a client publish rule for `ChatMessage`, `MapRealtime`, and
  `POST /api/announce`, which publishes an `Announcement` with `IRealtimePublisher`.

```bash
dotnet run --project samples/Realtime/Realtime.Server
```

Open the page in two windows and chat. To announce: `curl -X POST "http://localhost:5000/api/announce?text=hi"`.