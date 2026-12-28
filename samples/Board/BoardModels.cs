using System.Collections.Generic;
using NetWasm.UI.Reactive.Models;

namespace Board;

/// <summary>A card as an API would send it: a plain record the app doesn't own or make reactive.</summary>
public sealed record CardDto(int Id, string Title, string Notes, List<string> Tags);

/// <summary>
/// An edit model of <see cref="CardDto"/> for the edit form: its members are signals, and it knows what differs from
/// the values it was loaded with (IsDirty, ChangedMembers), so Save and Revert need no hand-written tracking.
/// </summary>
[EditModel(typeof(CardDto))]
public partial class CardEdit;
