#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    // init accessors on the netstandard2.1 build.
    internal static class IsExternalInit { }

    /// <summary>The compiler reads it by name; .NET 9 and later have it (TemplateRuntime's IList overloads).</summary>
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    internal sealed class OverloadResolutionPriorityAttribute : Attribute
    {
        public OverloadResolutionPriorityAttribute(int priority) => Priority = priority;

        public int Priority { get; }
    }
}
#endif
