using NetWasm.UI.Reactive.Models;

namespace Site.Demos;

/// <summary>A card as an API would send it: a plain record the app doesn't make reactive.</summary>
public sealed record CardDto(int Id, string Title);

/// <summary>
/// An edit model of <see cref="CardDto"/> for the editor. Its members are signals (TitleSignal), and it knows what
/// differs from the values it was loaded with: IsDirty, ChangedMembers, AcceptChanges, RevertChanges.
/// </summary>
[EditModel(typeof(CardDto))]
public partial class CardEdit;
