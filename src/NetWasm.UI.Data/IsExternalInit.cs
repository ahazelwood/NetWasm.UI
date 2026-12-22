#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices;

// init accessors in the netstandard2.1 build (compile-time only; apps run the net10.0 builds).
internal static class IsExternalInit
{
}
#endif
