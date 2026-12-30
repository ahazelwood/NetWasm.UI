using System;
using System.Diagnostics;

namespace NetWasm.UI.Reactive;

/// <summary>
/// On a method in a template's <c>@code</c>: calls it each time <see cref="Member"/> has another value, as
/// <c>Html.Watch</c> in <c>OnInit</c> does: <c>[Watch(nameof(Selected))] private void OnSelected(Station now, Station before)</c>.
/// </summary>
/// <remarks>
/// The method takes the new value and the old one, only the new one, or nothing, and returns nothing. It isn't called for
/// the value the component starts with; for that, see <see cref="EffectAttribute"/>. Repeat the attribute to follow more
/// than one value. The attribute is only read at compile time and is not kept in the compiled app.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
[Conditional("NETWASM_UI_KEEP_ATTRIBUTES")]
public sealed class WatchAttribute : Attribute
{
    /// <param name="member">
    /// What to follow: <c>nameof(Selected)</c>, or a member of one, <c>nameof(Room.Selected)</c>, which is followed as
    /// written. A property, or a field that holds a signal.
    /// </param>
    public WatchAttribute(string member) => Member = member;

    public string Member { get; }
}
