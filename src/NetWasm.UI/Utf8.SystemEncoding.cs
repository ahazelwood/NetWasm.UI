#if NET
using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NetWasm.UI;

// The opt-in to Encoding.UTF8 (MSBuild: <NetWasmUIUseSystemUtf8>true</NetWasmUIUseSystemUtf8>). An app that ships
// Encoding.UTF8 anyway (HttpClient, System.Text.Json) pays nothing more for it, and then
// doesn't carry Utf8's own encoder as well. The NetWasm compiler folds UseSystemUtf8 to the project's value before it decides what is
// reachable, so a module carries Encoding.UTF8 or Utf8's own code, never both. Where the project doesn't set the
// switch, ILLink/ILLink.Substitutions.xml (featuredefault) folds it to false: an app that sets nothing keeps the
// small encoder, and nothing here reaches its module.
//
// This is the one file of src/NetWasm.UI the Encoding.UTF8 guard (Utf8Tests) allows outside the server build.
internal static partial class Utf8
{
    internal const string UseSystemUtf8Switch = "NetWasm.UI.UseSystemUtf8";

    [FeatureSwitchDefinition(UseSystemUtf8Switch)]
    internal static bool UseSystemUtf8 => AppContext.TryGetSwitch(UseSystemUtf8Switch, out var on) && on;

    // Each gives the bytes or chars of its Utf8 counterpart (U+FFFD for lone surrogates and invalid input, as Utf8 does),
    // and ArgumentOutOfRangeException for a range outside the array. Only the exception for a string over 2 GB of UTF-8
    // differs (ArgumentException, not OverflowException), and NetWasm.UI never catches either.
    private static int SystemCount(string value, int start) => Encoding.UTF8.GetByteCount(value.AsSpan(start));

    private static int SystemWrite(string value, byte[] buffer, int at) =>
        Encoding.UTF8.GetBytes(value, 0, value.Length, buffer, at);

    private static byte[] SystemGetBytes(string value) => Encoding.UTF8.GetBytes(value);

    private static string SystemGetString(byte[] bytes, int index, int count) => Encoding.UTF8.GetString(bytes, index, count);
}
#endif
