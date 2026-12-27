using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime;

/// <summary>Registers the app's realtime connection: <c>builder.Services.AddRealtime(o =&gt; o.UseMessagePack())</c>.</summary>
public static class RealtimeAppServicesExtensions
{
    /// <summary>
    /// Registers the app's realtime connection (<see cref="RealtimeClient"/>), in JSON, and an
    /// <see cref="Reactive.EventChannel{T}"/> for every <see cref="IRealtimeEvent"/> type the app sees and for
    /// <see cref="RealtimeReconnected"/>. Components subscribe to them like to local events; the connection opens when
    /// the first handler subscribes (or <see cref="RealtimeClient"/> is injected).
    /// </summary>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddRealtime(this NetWasmAppServices services) => throw NotRewritten();

    /// <summary>
    /// Registers the app's realtime connection like <see cref="AddRealtime(NetWasmAppServices)"/>, configured by
    /// <paramref name="configure"/>: <c>AddRealtime(o =&gt; o.UseMessagePack().Receive&lt;OrderUpdated&gt;())</c>.
    /// </summary>
    /// <remarks>
    /// The generator reads <paramref name="configure"/> at compile time, to write only the codecs of the chosen format and
    /// of the <see cref="RealtimeOptions.Receive{T}"/> types, so its <see cref="RealtimeOptions.UseJson"/>,
    /// <see cref="RealtimeOptions.UseMessagePack"/> and <see cref="RealtimeOptions.Receive{T}"/> calls must be made on the
    /// lambda's parameter, unconditionally, and the parameter must not be passed to other methods (error NWUI213).
    /// <see cref="RealtimeOptions.Path"/> and <see cref="RealtimeOptions.UseTransport"/> are read at run time.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The call was not rewritten (the generator is not running for this project).</exception>
    public static NetWasmAppServices AddRealtime(this NetWasmAppServices services, Action<RealtimeOptions> configure) => throw NotRewritten();

    private static InvalidOperationException NotRewritten() => new(
        "AddRealtime() is rewritten at compile time by the NwUi source generator, which did not run for this call. " +
        "Reference the NwUi.Realtime package and include NetWasm.UI.Generated in InterceptorsNamespaces.");
}

/// <summary>The options of <see cref="RealtimeAppServicesExtensions.AddRealtime(NetWasmAppServices, Action{RealtimeOptions})"/>.</summary>
public sealed class RealtimeOptions
{
    private string path = "_nwui/live";

    internal RealtimeOptions()
    {
    }

    /// <summary>The wire format of the events; <see cref="ServerFormat.Json"/> unless <see cref="UseMessagePack"/> is called. The server sends each connection the format it asks for.</summary>
    public ServerFormat Format { get; private set; }

    /// <summary>
    /// The server's realtime endpoint, relative to <see cref="NetWasmAppServices.BaseUri"/> or absolute; the default is
    /// <c>_nwui/live</c>, as <c>MapRealtime()</c> maps it.
    /// </summary>
    public string Path
    {
        get => path;
        set => path = string.IsNullOrEmpty(value) ? throw new ArgumentException("The path must not be empty.", nameof(value)) : value;
    }

    /// <summary>The transport; <c>null</c> for the default, Server-Sent Events (<see cref="UseSse"/>).</summary>
    [Experimental("NWUIEXP001")]
    public IRealtimeTransport? Transport { get; private set; }

    /// <summary>JSON, with codecs the source generator writes (the default).</summary>
    public RealtimeOptions UseJson()
    {
        Format = ServerFormat.Json;
        return this;
    }

    /// <summary>MessagePack, with codecs the source generator writes: smaller events, sent base64 in the event stream.</summary>
    public RealtimeOptions UseMessagePack()
    {
        Format = ServerFormat.MessagePack;
        return this;
    }

    /// <summary>
    /// Receives only events of type <typeparamref name="T"/> and of the other <c>Receive</c> types, instead of every
    /// <see cref="IRealtimeEvent"/> type the app sees: the generator writes codecs and channels for those only, and the
    /// app ignores the rest. Read at compile time.
    /// </summary>
    /// <typeparam name="T">An event type.</typeparam>
    public RealtimeOptions Receive<T>()
        where T : IRealtimeEvent => this;

    /// <summary>Server-Sent Events, with publishes as HTTP POSTs (the default).</summary>
    public RealtimeOptions UseSse()
    {
        Transport = null;
        return this;
    }

    /// <summary>Another transport, such as a test double; the app disposes it when it stops.</summary>
    /// <param name="transport">The transport.</param>
    [Experimental("NWUIEXP001")]
    public RealtimeOptions UseTransport(IRealtimeTransport transport)
    {
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        return this;
    }

    /// <summary>
    /// Runs <paramref name="configure"/> on new options and checks it chose <paramref name="format"/>, which the generator
    /// read from it. Called by generated code.
    /// </summary>
    /// <exception cref="InvalidOperationException">The format chosen at run time is not the one the generator read.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RealtimeOptions Create(Action<RealtimeOptions>? configure, ServerFormat format)
    {
        var options = new RealtimeOptions();
        configure?.Invoke(options);
        if (options.Format != format)
        {
            throw new InvalidOperationException(
                $"AddRealtime: the options chose {options.Format} at run time, but the source generator read {format} from them. " +
                "Call UseJson or UseMessagePack on the lambda's parameter, unconditionally.");
        }

        return options;
    }
}
