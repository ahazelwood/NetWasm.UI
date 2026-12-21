using System;

namespace NetWasm.UI;

/// <summary>
/// Content passed from a parent into a component (Blazor's <c>RenderFragment</c>, Svelte's snippet).
/// The content is built where the component renders it (<c>@render(ChildContent)</c>), so it is owned by
/// the component's scope and torn down with it. Rendering a slot twice builds it twice.
/// </summary>
public sealed class Slot : Fragment
{
    private readonly Func<Content[]> build;

    public Slot(Func<Content[]> build)
    {
        this.build = build;
    }

    public Slot(Func<Content> build)
    {
        this.build = () => new[] { build() };
    }

    /// <summary>
    /// A slot of plain text, which <see cref="Text"/> gives back. A template passes content that is only text this way
    /// to a slot property marked <see cref="SlotTextAttribute"/> (<c>&lt;SelectItem Value="fr"&gt;France&lt;/SelectItem&gt;</c>).
    /// </summary>
    public Slot(string text)
    {
        // The text lives in the build function's target, not in a field of Slot: a field would make every slot of
        // every app bigger, also in apps that never make a text slot. And Apply needs no branch for this form.
        build = new TextBuild(text ?? throw new ArgumentNullException(nameof(text))).Build;
    }

    /// <summary>
    /// The text of a slot made of plain text (see <see cref="Slot(string)"/>), as written, before the DOM collapses its
    /// white space; null for any other slot. A component can use it as the content's text without reading the DOM, while
    /// building and on the server too: a select shows the chosen option's text this way.
    /// </summary>
    public string? Text => (build.Target as TextBuild)?.Text;

    protected override void Apply(Element parent) => parent.Add(build());

    private sealed class TextBuild(string text)
    {
        public string Text { get; } = text;

        public Content[] Build() => new Content[] { Text };
    }
}

/// <summary>
/// A slot that takes an argument (Blazor's <c>RenderFragment&lt;T&gt;</c>): a parent passes a template for each item,
/// the component renders it with <c>@render(Cell, row)</c> or <c>Cell.With(row)</c>. In a template, fill it with
/// <c>&lt;template slot="Cell" context="row"&gt;…&lt;/template&gt;</c>.
/// </summary>
public sealed class Slot<T>
{
    private readonly Func<T, Content[]> build;

    public Slot(Func<T, Content[]> build)
    {
        this.build = build ?? throw new ArgumentNullException(nameof(build));
    }

    public Slot(Func<T, Content> build)
    {
        if (build is null)
        {
            throw new ArgumentNullException(nameof(build));
        }

        this.build = arg => new[] { build(arg) };
    }

    /// <summary>The slot's content for <paramref name="arg"/>; built where it is inserted.</summary>
    public Fragment With(T arg) => new Slot(() => build(arg));
}
