using NetWasm.UI.Dom;

namespace NetWasm.UI.Testing;

// Answers DomEvent.TargetMatches and TargetAttribute for one event's target, as target.mjs does in the browser. Disposed
// when the event has been dispatched: a browser can't answer after that either, so a handler that asks after an await
// must not pass its test.
internal sealed class FakeTarget(FakeDomHost dom, FakeDomHost.FakeNode? target) : ITargetHost, IDisposable
{
    private FakeDomHost.FakeNode? target = target;

    public void Dispose() => target = null;

    public bool TargetMatches(string selector, int withinId)
    {
        var match = Selector.Parse(selector).Closest(target);
        if (match is null || withinId == 0)
        {
            return match is not null;
        }

        return dom.Nodes.TryGetValue(withinId, out var within) && within.Descendants().Contains(match);
    }

    public string? TargetAttribute(string name, string? selector)
    {
        var from = selector is null ? target : Selector.Parse(selector).Closest(target);
        return from?.Attributes.GetValueOrDefault(name);
    }
}
