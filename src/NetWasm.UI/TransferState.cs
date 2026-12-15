using System;
using System.Collections.Generic;
using System.Text;

namespace NetWasm.UI;

/// <summary>A DOM host that can read the transfer state a server render wrote into the page.</summary>
internal interface ITransferStateSource
{
    /// <summary>The page's transfer state JSON, or empty when there is none.</summary>
    string? ReadState();
}

/// <summary>
/// The values of keyed resources (<c>Resource.Create(key, ...)</c>) carried from a server render to the hydrating
/// client, so the client does not load them again. The server records them and writes them into the page as one JSON
/// object of strings (<c>&lt;script type="application/json" id="nwui-state"&gt;</c>); the browser host loads that
/// object on the first <see cref="TryTake"/> (from the renderer's host, see <see cref="ITransferStateSource"/>), and each
/// value is taken once.
/// </summary>
/// <remarks>
/// The format is a flat object of string values, read and written here with ASCII loops so the client needs neither
/// System.Text.Json nor the Unicode tables (see docs/deployment.md, "Keeping the Wasm small").
/// </remarks>
internal static class TransferState
{
#if NWUI_ISOLATED
    // Per server render (see RenderState); the fields below mirror the static fields of the other builds.
    internal sealed class State
    {
        internal Dictionary<string, string>? Incoming;
        internal Dictionary<string, string>? Outgoing;
        internal bool Loaded;
        internal bool Mounted;
    }

    private static Dictionary<string, string>? incoming
    {
        get => RenderState.Current.Transfer.Incoming;
        set => RenderState.Current.Transfer.Incoming = value;
    }

    private static Dictionary<string, string>? outgoing
    {
        get => RenderState.Current.Transfer.Outgoing;
        set => RenderState.Current.Transfer.Outgoing = value;
    }

    private static bool loaded
    {
        get => RenderState.Current.Transfer.Loaded;
        set => RenderState.Current.Transfer.Loaded = value;
    }

    private static bool mounted
    {
        get => RenderState.Current.Transfer.Mounted;
        set => RenderState.Current.Transfer.Mounted = value;
    }
#else
    private static Dictionary<string, string>? incoming;
    private static Dictionary<string, string>? outgoing;
    private static bool loaded;
    private static bool mounted;
#endif

    // Values of data libraries (HydrationData) are stored under "$:" + key. A manual key that starts with '$' gets
    // another '$', so manual keys never collide with them; every other manual key is stored as it is.
    private const string OwnedPrefix = "$:";

    /// <summary>The element id of the state script in a server-rendered page.</summary>
    internal const string ElementId = "nwui-state";

    /// <summary>True during a server render: keyed resources record their values.</summary>
    internal static bool Recording => outgoing is not null;

    internal static void BeginRecording() => outgoing = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Stops recording and returns the recorded values as JSON, or null when there are none.</summary>
    internal static string? EndRecording()
    {
        var values = outgoing;
        outgoing = null;
        return values is null || values.Count == 0 ? null : Write(values);
    }

    internal static void Record(string key, string value)
    {
        if (outgoing is not null)
        {
            outgoing[Manual(key)] = value;
        }
    }

    /// <summary>Records a data library's value for <paramref name="key"/>; the first value recorded for a key is kept.</summary>
    internal static void RecordOwned(string key, string value) => outgoing?.TryAdd(OwnedPrefix + key, value);

    /// <summary>Loads the state a server rendered into the page. Malformed JSON is ignored (the client then loads the data itself).</summary>
    internal static void Load(string? json)
    {
        loaded = true;
        incoming = null;
        if (json is null || json.Length == 0)
        {
            return;
        }

        try
        {
            incoming = Read(json);
        }
        catch (FormatException)
        {
            incoming = null;
        }
    }

    /// <summary>Takes (and forgets) the value the server recorded for <paramref name="key"/>.</summary>
    internal static bool TryTake(string key, out string value) => TryTakeStored(Manual(key), out value);

    /// <summary>
    /// Takes a data library's value for <paramref name="key"/>: only while the first root mounts, so a later navigation
    /// never starts from data the server loaded for another page state.
    /// </summary>
    internal static bool TryTakeOwned(string key, out string value)
    {
        if (mounted)
        {
            DropOwned();
            value = string.Empty;
            return false;
        }

        return TryTakeStored(OwnedPrefix + key, out value);
    }

    /// <summary>
    /// Called after each root has mounted; the first call ends initial hydration. From then on the data libraries' values
    /// nobody took are dropped (on their next <see cref="TryTakeOwned"/>; only a flag here, so apps without them pay
    /// nothing). Values of keyed resources stay, as before.
    /// </summary>
    internal static void EndInitialMount() => mounted = true;

    private static void DropOwned()
    {
        if (incoming is not { Count: > 0 } values)
        {
            return;
        }

        List<string>? owned = null;
        foreach (var key in values.Keys)
        {
            if (key.Length > 1 && key[0] == '$' && key[1] == ':')
            {
                (owned ??= new List<string>()).Add(key);
            }
        }

        if (owned is not null)
        {
            foreach (var key in owned)
            {
                values.Remove(key);
            }
        }
    }

    private static string Manual(string key) => key.Length > 0 && key[0] == '$' ? "$" + key : key;

    private static bool TryTakeStored(string key, out string value)
    {
        // Read on first use, so an app without keyed resources never links the host's reader or the parser below.
        if (!loaded)
        {
            loaded = true;
            if (Dom.Renderer.Host is ITransferStateSource host)
            {
                Load(host.ReadState());
            }
        }

        if (incoming is not null && incoming.TryGetValue(key, out var v))
        {
            incoming.Remove(key);
            value = v;
            return true;
        }

        value = string.Empty;
        return false;
    }

    internal static void Reset()
    {
        incoming = null;
        outgoing = null;
        loaded = false;
        mounted = false;
    }

    /// <summary>
    /// Writes a JSON object of strings that is safe inside an HTML <c>&lt;script&gt;</c> element: <c>&lt;</c>,
    /// <c>&gt;</c> and <c>&amp;</c> are escaped (no <c>&lt;/script&gt;</c> or <c>&lt;!--</c> can appear), as are
    /// U+2028 and U+2029.
    /// </summary>
    internal static string Write(Dictionary<string, string> values)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        var first = true;
        foreach (var pair in values)
        {
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            WriteString(sb, pair.Key);
            sb.Append(':');
            WriteString(sb, pair.Value);
        }

        sb.Append('}');
        return sb.ToString();
    }

    private static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ' || c == '<' || c == '>' || c == '&' || c == '\u2028' || c == '\u2029')
                    {
                        sb.Append("\\u").Append(Hex((c >> 12) & 0xF)).Append(Hex((c >> 8) & 0xF)).Append(Hex((c >> 4) & 0xF)).Append(Hex(c & 0xF));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    private static char Hex(int v) => (char)(v < 10 ? '0' + v : 'a' + v - 10);

    internal static Dictionary<string, string> Read(string json)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        SkipSpace(json, ref i);
        Expect(json, ref i, '{');
        SkipSpace(json, ref i);
        if (i < json.Length && json[i] == '}')
        {
            return values;
        }

        while (true)
        {
            SkipSpace(json, ref i);
            var key = ReadString(json, ref i);
            SkipSpace(json, ref i);
            Expect(json, ref i, ':');
            SkipSpace(json, ref i);
            values[key] = ReadString(json, ref i);
            SkipSpace(json, ref i);
            if (i < json.Length && json[i] == ',')
            {
                i++;
                continue;
            }

            Expect(json, ref i, '}');
            return values;
        }
    }

    private static void SkipSpace(string s, ref int i)
    {
        while (i < s.Length && (s[i] == ' ' || s[i] == '\n' || s[i] == '\r' || s[i] == '\t'))
        {
            i++;
        }
    }

    private static void Expect(string s, ref int i, char c)
    {
        if (i >= s.Length || s[i] != c)
        {
            throw new FormatException("Malformed transfer state.");
        }

        i++;
    }

    private static string ReadString(string s, ref int i)
    {
        Expect(s, ref i, '"');
        var sb = new StringBuilder();
        while (true)
        {
            if (i >= s.Length)
            {
                throw new FormatException("Malformed transfer state.");
            }

            var c = s[i++];
            if (c == '"')
            {
                return sb.ToString();
            }

            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (i >= s.Length)
            {
                throw new FormatException("Malformed transfer state.");
            }

            var e = s[i++];
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (i + 4 > s.Length)
                    {
                        throw new FormatException("Malformed transfer state.");
                    }

                    var v = 0;
                    for (var k = 0; k < 4; k++)
                    {
                        v = (v << 4) | HexValue(s[i++]);
                    }

                    sb.Append((char)v);
                    break;
                default:
                    throw new FormatException("Malformed transfer state.");
            }
        }
    }

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9')
        {
            return c - '0';
        }

        if (c >= 'a' && c <= 'f')
        {
            return c - 'a' + 10;
        }

        if (c >= 'A' && c <= 'F')
        {
            return c - 'A' + 10;
        }

        throw new FormatException("Malformed transfer state.");
    }
}
