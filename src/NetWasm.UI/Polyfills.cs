#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    // init accessors on the netstandard2.1 build.
    internal static class IsExternalInit { }

    // Lets an added overload stand back for the shipped ones (Html.Routes, Html.Route).
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, Inherited = false)]
    internal sealed class OverloadResolutionPriorityAttribute : Attribute
    {
        public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;

        public int Priority { get; }
    }
}
#endif
