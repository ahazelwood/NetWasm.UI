using System;
using System.Collections.Generic;
using NetWasm.UI;
using NetWasm.UI.Reactive;
using NetWasm.UI.Realtime;
using Realtime.Shared;
using static NetWasm.UI.Binding;
using static NetWasm.UI.Html;

namespace Realtime.Client;

/// <summary>
/// A chat: server events arrive on EventChannel&lt;T&gt; like local events, and the subscriptions end with the component.
/// </summary>
public sealed class ChatRoot : Component
{
    private readonly Signal<string> name = new("guest");
    private readonly Signal<string> text = new(string.Empty);
    private readonly Signal<IReadOnlyList<string>> log = new(Array.Empty<string>());
    private RealtimeClient realtime = null!;

    protected override Node Build()
    {
        realtime = Inject<RealtimeClient>();
        Inject<EventChannel<ChatMessage>>().Subscribe(m => Add(m.Name + ": " + m.Text));
        Inject<EventChannel<Announcement>>().Subscribe(a => Add("[" + a.Text + "]"));
        // Events sent while the connection was down are not replayed: reload what the page shows instead.
        Inject<EventChannel<RealtimeReconnected>>().Subscribe(_ => Add("(reconnected)"));

        return Main(
            H1("Realtime chat"),
            Label("Name ", Input(Id("name"), Spread(Bind(name)))),
            Label("Message ", Input(Id("text"), Spread(Bind(text)))),
            Button(Id("send"), OnClick(Send), "Send"),
            Pre(Id("log"), Text(() => string.Join("\n", log.Value))));
    }

    private async void Send()
    {
        var message = new ChatMessage(name.Value, text.Value);
        text.Value = string.Empty;
        // The server skips this connection, so show the message here.
        Add(message.Name + ": " + message.Text);
        try
        {
            await realtime.PublishAsync(message);
        }
        catch (RealtimePublishException e)
        {
            Add("(not sent: " + e.StatusCode + ")");
        }
    }

    private void Add(string line)
    {
        var lines = new List<string>(log.Value) { line };
        log.Value = lines;
    }
}