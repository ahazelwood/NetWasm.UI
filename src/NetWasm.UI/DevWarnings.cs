using System;

namespace NetWasm.UI;

/// <summary>
/// Warnings about likely mistakes, shown in debug builds only. Debug builds of a browser app set
/// <see cref="Handler"/> (to <c>console.warn</c>) from the generated module initializer that calls
/// <c>DevReload.Install</c>; release builds never set it, so a warning costs a null check.
/// </summary>
internal static class DevWarnings
{
    internal static Action<string>? Handler;
}
