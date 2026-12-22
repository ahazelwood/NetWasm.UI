using NetWasm.UI.Realtime;

namespace Realtime.Shared;

/// <summary>A chat line. Browsers publish it themselves (AllowClientPublish on the server).</summary>
[RealtimeEvent("chat.message")]
public sealed record ChatMessage(string Name, string Text) : IRealtimeEvent;

/// <summary>A notice the server publishes to everyone (POST /api/announce).</summary>
public sealed record Announcement(string Text) : IRealtimeEvent;