using System;

namespace NetWasm.UI.Realtime;

/// <summary>Kinds of <see cref="Audience"/>, combined in a client publish rule (<c>AllowClientPublish</c>).</summary>
[Flags]
public enum AudienceKinds
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary><see cref="Audience.All"/>: every connection in the sender's partition.</summary>
    All = 1,

    /// <summary><see cref="Audience.User(string)"/>: the connections of one user in the sender's partition.</summary>
    User = 2,

    /// <summary><see cref="Audience.Group(string)"/>: the connections in a group, in the sender's partition.</summary>
    Group = 4,

    /// <summary><see cref="Audience.Partition(string)"/>: every connection of another partition. Server code only.</summary>
    Partition = 8,
}

/// <summary>
/// Who receives a realtime event. Every audience but <see cref="Partition(string)"/> stays inside the sender's partition
/// (its tenant, with <c>PartitionBy</c>): <see cref="All"/> is everyone in the tenant, never everyone on the server.
/// </summary>
public readonly struct Audience : IEquatable<Audience>
{
    private readonly AudienceKinds kind;

    private Audience(AudienceKinds kind, string? value)
    {
        this.kind = kind;
        Value = value;
    }

    /// <summary>Every connection in the sender's partition; also <c>default(Audience)</c>.</summary>
    public static Audience All => default;

    /// <summary>The kind: one of <see cref="AudienceKinds.All"/>, <see cref="AudienceKinds.User"/>, <see cref="AudienceKinds.Group"/> and <see cref="AudienceKinds.Partition"/>.</summary>
    public AudienceKinds Kind => kind == AudienceKinds.None ? AudienceKinds.All : kind;

    /// <summary>The user ID, group name or partition ID; <c>null</c> for <see cref="All"/>.</summary>
    public string? Value { get; }

    /// <summary>The connections of the user <paramref name="id"/> (the server's user ID, by default the NameIdentifier claim) in the sender's partition.</summary>
    /// <param name="id">The user ID.</param>
    public static Audience User(string id) => new(AudienceKinds.User, Check(id, nameof(id)));

    /// <summary>The connections the server added to the group <paramref name="name"/>, in the sender's partition.</summary>
    /// <param name="name">The group name.</param>
    public static Audience Group(string name) => new(AudienceKinds.Group, Check(name, nameof(name)));

    /// <summary>
    /// Every connection of the partition <paramref name="id"/>, whatever the sender's: the only audience that crosses
    /// partitions. Server code only; a client publish to it is refused.
    /// </summary>
    /// <param name="id">The partition ID.</param>
    public static Audience Partition(string id) => new(AudienceKinds.Partition, Check(id, nameof(id)));

    /// <inheritdoc/>
    public bool Equals(Audience other) => Kind == other.Kind && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Audience other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => ((int)Kind * 397) ^ (Value is null ? 0 : StringComparer.Ordinal.GetHashCode(Value));

    /// <summary>The audience as it travels in a header: <c>all</c>, <c>user:ada</c>, <c>group:room%201</c>, <c>partition:acme</c>.</summary>
    public override string ToString() => Kind switch
    {
        AudienceKinds.User => "user:" + Uri.EscapeDataString(Value!),
        AudienceKinds.Group => "group:" + Uri.EscapeDataString(Value!),
        AudienceKinds.Partition => "partition:" + Uri.EscapeDataString(Value!),
        _ => "all",
    };

    /// <summary>Compares two audiences.</summary>
    public static bool operator ==(Audience left, Audience right) => left.Equals(right);

    /// <summary>Compares two audiences.</summary>
    public static bool operator !=(Audience left, Audience right) => !left.Equals(right);

    // Reads ToString's form; false for anything else.
    internal static bool TryParse(string? text, out Audience audience)
    {
        audience = default;
        if (text is null)
        {
            return false;
        }

        if (text == "all")
        {
            audience = All;
            return true;
        }

        var colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1)
        {
            return false;
        }

        var kind = text.Substring(0, colon) switch
        {
            "user" => AudienceKinds.User,
            "group" => AudienceKinds.Group,
            "partition" => AudienceKinds.Partition,
            _ => AudienceKinds.None,
        };
        if (kind == AudienceKinds.None)
        {
            return false;
        }

        string value;
        try
        {
            value = Uri.UnescapeDataString(text.Substring(colon + 1));
        }
        catch (UriFormatException)
        {
            return false;
        }

        audience = new Audience(kind, value);
        return true;
    }

    private static string Check(string value, string name)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException("The value must not be null or empty.", name);
        }

        return value;
    }
}
