namespace NetWasm.UI.AspNetCore;

/// <summary>
/// How many server renders an ASP.NET Core app runs at once and how many wait (preview). One limit per app, shared by
/// every <c>MapNetWasmUI</c> render endpoint; API endpoints are not counted. Set it with
/// <c>builder.Services.AddNetWasmUI(o =&gt; ...)</c>. See docs/ssr.md, "Concurrent renders".
/// </summary>
public sealed class NetWasmUIOptions
{
    internal const int DefaultPermitLimit = 64;

    internal const int DefaultQueueLimit = 256;

    /// <summary>
    /// How many renders run at once, including those waiting for data. At least 1. A render holds its permit until
    /// every load it started has finished, so this also caps the concurrent calls renders make to a database or API:
    /// set it to what such a dependency (a connection pool) allows. Default 64.
    /// </summary>
    public int PermitLimit { get; set; } = DefaultPermitLimit;

    /// <summary>
    /// How many requests wait, oldest first, when every permit is taken. 0: none waits; a request that finds no permit
    /// gets the client shell at once. A request that finds the queue full gets the shell too. Default 256.
    /// </summary>
    public int QueueLimit { get; set; } = DefaultQueueLimit;

    /// <summary>
    /// How long a request waits in the queue before it gets the client shell instead (the browser renders the page).
    /// Positive, or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>. The default for
    /// <c>ServerRenderOptions.QueueTimeout</c>, which the per-request <c>configure</c> callback can change. Default 1 second.
    /// </summary>
    public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromSeconds(1);

    // The first problem with the options, or null.
    internal string? Validate()
    {
        if (PermitLimit < 1)
        {
            return $"NetWasmUIOptions.PermitLimit must be at least 1 (it is {PermitLimit}).";
        }

        if (QueueLimit < 0)
        {
            return $"NetWasmUIOptions.QueueLimit must not be negative (it is {QueueLimit}); 0 means no request waits.";
        }

        if (!IsQueueTimeout(QueueTimeout) || QueueTimeout == TimeSpan.Zero)
        {
            return $"NetWasmUIOptions.QueueTimeout must be positive (at most {int.MaxValue} ms) or Timeout.InfiniteTimeSpan (it is {QueueTimeout}).";
        }

        return null;
    }

    // Zero (no waiting), positive up to CancelAfter's limit, or infinite.
    internal static bool IsQueueTimeout(TimeSpan value) =>
        value == System.Threading.Timeout.InfiniteTimeSpan || (value >= TimeSpan.Zero && value.TotalMilliseconds <= int.MaxValue);
}
