using System;
using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;

namespace NetWasm.UI;

/// <summary>
/// Shows the component that a factory returns, and builds a new one when the factory changes (Vue's
/// <c>&lt;component :is&gt;</c>). Made by <see cref="Html.DynamicComponent"/> or <c>&lt;DynamicComponent Component="@factory" /&gt;</c>.
/// </summary>
/// <remarks>
/// The factory is compared with the one shown using delegate equality: the same method on the same target counts as
/// the same factory, so a method group (<c>Component="@(edit ? Editor : Viewer)"</c>) only rebuilds when the choice
/// changes, even though C# creates a new delegate each time. A lambda that captures nothing, or only <c>this</c>, also
/// compares equal to itself. Reading other signals in the factory expression doesn't rebuild the component unless the
/// factory it returns is a different one.
/// </remarks>
internal sealed class DynamicRegion : Fragment
{
    private readonly Func<Func<Component>?> factory;
    private readonly Content[] attributes;

    public DynamicRegion(Func<Func<Component>?> factory, Content[] attributes)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.attributes = attributes ?? Array.Empty<Content>();
    }

    protected override void Apply(Element parent)
    {
        var owner = Scope.Current;
        var anchor = new Anchor();
        Renderer.AppendChild(parent.Id, anchor.Id);

        Func<Component>? shown = null;
        var started = false;
        Scope? branch = null;
        Node? current = null;
        Effect? self = null; // out here, so that a run that changes nothing allocates nothing for it

        _ = new Effect(() =>
        {
            var next = factory();
            if (started && (ReferenceEquals(next, shown) || (next is not null && next.Equals(shown))))
            {
                return;
            }

            started = true;
            shown = next;
            self = (Effect)Tracker.Current!;
            Tracker.Untracked(() =>
            {
                // Disposing the branch also disposes what the component made: its effects, cleanups and listeners.
                current?.Remove();
                var error = branch?.DisposeAll();
                current = null;
                branch = null;

                if (next is null)
                {
                    error?.Throw();
                    return;
                }

                // The component is created inside the branch scope, so anything its constructor or property
                // initializers create is disposed with it, and it sees the context of the place it's shown.
                branch = new Scope(owner);
                branch.DrivenBy(self);
                try
                {
                    current = branch.Run(() =>
                    {
                        var component = next();
                        if (attributes.Length > 0)
                        {
                            component.Attributes = Join(component.Attributes, attributes);
                        }

                        return component.Render();
                    });
                }
                catch
                {
                    // What the component made before it threw (effects, cleanups) goes now, not with the next choice.
                    // The error itself goes on to the boundary, also when one of those cleanups throws.
                    _ = branch.DisposeAll();
                    branch = null;
                    throw;
                }

                Renderer.InsertBefore(anchor.Id, current.Id);
                error?.Throw();
            });
        });
    }

    // The component's own attributes (set by the factory) come first, then the tag's, which win where both set one.
    private static Content[] Join(Content[] own, Content[] given)
    {
        if (own.Length == 0)
        {
            return given;
        }

        var all = new Content[own.Length + given.Length];
        Array.Copy(own, all, own.Length);
        Array.Copy(given, 0, all, own.Length, given.Length);
        return all;
    }
}
