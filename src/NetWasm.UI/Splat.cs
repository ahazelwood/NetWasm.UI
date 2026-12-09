using System;
using System.Collections.Generic;
using NetWasm.UI.Dom;

namespace NetWasm.UI;

/// <summary>
/// Applies a set of attributes and listeners (typically a component's <see cref="Component.Attributes"/>) to an
/// element. Items are applied in order, so later ones win; <c>class</c> and <c>style</c> values are joined with
/// the element's own (<c>baseClass</c>/<c>baseStyle</c>) instead of replacing it. Nested splats are flattened.
/// </summary>
internal sealed class Splat : IContent
{
    private readonly Content[]? items;
    private readonly string? baseClass;
    private readonly string? baseStyle;
    private readonly Attr? lastClass;
    private readonly bool copyListeners;
    private readonly bool baseInMarkup;

    public Splat(Content[]? items, string? baseClass, string? baseStyle)
        : this(items, baseClass, baseStyle, null, copyListeners: true)
    {
    }

    // baseInMarkup: the element already has baseClass/baseStyle (a template's static class/style, cloned with its
    // markup), so class/style is only written when the items add to it.
    public Splat(Content[]? items, string? baseClass, string? baseStyle, bool baseInMarkup)
        : this(items, baseClass, baseStyle, null, copyListeners: true)
    {
        this.baseInMarkup = baseInMarkup;
    }

    /// <param name="items">The attributes, listeners and other content to apply, in order.</param>
    /// <param name="baseClass">The element's own class, already in the DOM; joined before the items' classes.</param>
    /// <param name="baseStyle">The element's own style, already in the DOM; joined before the items' styles.</param>
    /// <param name="lastClass">A class value joined after all of <paramref name="items"/>' classes (e.g. NavLink's active class).</param>
    /// <param name="copyListeners">False when <paramref name="items"/> is applied only once, so its listeners can be attached as they are.</param>
    public Splat(Content[]? items, string? baseClass, string? baseStyle, Attr? lastClass, bool copyListeners)
    {
        this.items = items;
        this.baseClass = baseClass;
        this.baseStyle = baseStyle;
        this.lastClass = lastClass;
        this.copyListeners = copyListeners;
    }

    public void ApplyTo(Element parent)
    {
        List<Attr>? classes = null;
        List<Attr>? styles = null;
        ApplyItems(parent, items, copyListeners, ref classes, ref styles);
        if (lastClass is not null)
        {
            (classes ??= new()).Add(lastClass);
        }

        // Hand-written code may not have put the base value on the element itself, so it is written even when nothing
        // is added to it. A template's base value is already in the markup: it is only written again, joined with
        // what the items add, when they add something.
        if (!string.IsNullOrEmpty(baseClass) && (classes is not null || !baseInMarkup))
        {
            (classes ??= new()).Insert(0, Attr.Static("class", baseClass!));
        }

        if (!string.IsNullOrEmpty(baseStyle) && (styles is not null || !baseInMarkup))
        {
            (styles ??= new()).Insert(0, Attr.Static("style", baseStyle!));
        }

        Merge(parent, "class", ' ', classes);
        Merge(parent, "style", ';', styles);
    }

    private static void ApplyItems(Element parent, Content[]? items, bool copyListeners, ref List<Attr>? classes, ref List<Attr>? styles)
    {
        if (items is null)
        {
            return;
        }

        for (var i = 0; i < items.Length; i++)
        {
            switch (items[i].Inner)
            {
                case Splat nested:
                    if (nested.baseClass is not null)
                    {
                        (classes ??= new()).Add(Attr.Static("class", nested.baseClass));
                    }

                    if (nested.baseStyle is not null)
                    {
                        (styles ??= new()).Add(Attr.Static("style", nested.baseStyle));
                    }

                    ApplyItems(parent, nested.items, nested.copyListeners, ref classes, ref styles);
                    if (nested.lastClass is not null)
                    {
                        (classes ??= new()).Add(nested.lastClass);
                    }

                    break;
                case Attr { Name: "class" } a when a.IsValue:
                    (classes ??= new()).Add(a);
                    break;
                case Attr { Name: "style" } a when a.IsValue:
                    (styles ??= new()).Add(a);
                    break;
                case Listener l when copyListeners:
                    // A listener remembers its handler id, so each application needs its own instance.
                    ((IContent)l.Copy()).ApplyTo(parent);
                    break;
                default:
                    items[i].ApplyTo(parent);
                    break;
            }
        }
    }

    private static void Merge(Element parent, string name, char separator, List<Attr>? parts)
    {
        if (parts is null)
        {
            return;
        }

        var dynamic = false;
        foreach (var p in parts)
        {
            dynamic |= p.DynamicValue is not null;
        }

        if (!dynamic)
        {
            Renderer.SetAttribute(parent.Id, name, Join(parts, separator) ?? string.Empty);
            return;
        }

        // When every part is empty the attribute is removed, as a lone Class(() => null) would do.
        var snapshot = parts.ToArray();
        _ = new AttrBinding(parent.Id, name, () => Join(snapshot, separator));
    }

    private static string? Join(IReadOnlyList<Attr> parts, char separator)
    {
        string? result = null;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            var value = p.DynamicValue is { } f ? f() : p.StaticValue;
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (result is null)
            {
                result = value;
            }
            else if (result[result.Length - 1] == separator)
            {
                result = string.Concat(result, value);
            }
            else
            {
                result = string.Concat(result, separator.ToString(), value);
            }
        }

        return result;
    }
}
