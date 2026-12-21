using NetWasm.UI.Reactive;

namespace Site.Demos;

/// <summary>A card as an API would send it: a plain record the app doesn't make reactive.</summary>
public sealed record CardDto(int Id, string Title);

/// <summary>
/// A reactive copy of <see cref="CardDto"/> for the editor. Its members are signals (TitleSignal for @bind), and it
/// knows what differs from the values it was loaded with: IsDirty, ChangedMembers, AcceptChanges, RevertChanges.
/// </summary>
[ReactiveView(typeof(CardDto))]
public partial class CardEdit;
