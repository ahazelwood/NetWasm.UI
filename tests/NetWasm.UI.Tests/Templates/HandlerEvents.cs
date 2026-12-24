using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests.Templates;

/// <summary>Events of every delegate shape a component can declare. OnRaised can be set but not read.</summary>
public class HandlerEvents : Component
{
    private Action<string>? hidden;

    public static List<HandlerEvents> All { get; } = new();

    public Action<string>? OnPick { get; set; }
    public Action<string, int>? OnPair { get; init; }
    public Action? OnCleared { get; set; }
    public Func<Task>? OnSave { get; set; }
    public Func<string, bool>? OnCheck { get; set; }
    public Action<string>? OnRaised { set => hidden = value; }

    public void Raise(string s) => hidden?.Invoke(s);

    protected override Node Build()
    {
        All.Add(this);
        return Span("e");
    }
}
