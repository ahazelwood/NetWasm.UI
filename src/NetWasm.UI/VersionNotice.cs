using System;
using static NetWasm.UI.Html;

namespace NetWasm.UI;

/// <summary>
/// Tells the user that another version of the app is online, in a message the app can write itself. It checks as
/// <see cref="AppVersion.Watch"/> does, also every hour, and shows nothing until there is another version. Put one in the root component:
/// <c>&lt;VersionNotice /&gt;</c>
/// </summary>
/// <remarks>
/// The message is in a <c>&lt;div class="nwui-version-notice"&gt;</c>, which also gets the attributes of the tag; the library has
/// no style for it. Screen readers read the message when it appears. An app without versioned files never shows it.
/// </remarks>
public sealed class VersionNotice : Component
{
    /// <summary>
    /// How often to check while the page is seen, as <see cref="AppVersion.Watch"/> takes it: every hour by default, for a page
    /// that is always in view, such as a dashboard. Null: only when the page is seen again.
    /// </summary>
    public TimeSpan? Interval { get; set; } = new TimeSpan(1, 0, 0);

    /// <summary>
    /// The message and its buttons, such as one that calls <see cref="AppVersion.Reload"/>. By default
    /// "A new version is online." and a button "Reload".
    /// </summary>
    public Slot? ChildContent { get; set; }

    /// <summary>
    /// The message once the running version is no longer online (<see cref="AppVersion.UpdateRequired"/>), so parts of the app may
    /// fail to load. By default the same as before.
    /// </summary>
    public Slot? Required { get; set; }

    protected override Node Build()
    {
        AppVersion.Watch(Interval);
        // The outer element is there from the start: a screen reader reads only what changes in a status it already knows.
        return Div(
            Attr("role", "status"),
            When(() => AppVersion.UpdateAvailable.Value && !Ended, () => Message(ChildContent)),
            When(() => Ended, () => Message(Required)));
    }

    // Without a message of its own for it, the first one stays as it is.
    private bool Ended => Required is not null && AppVersion.UpdateRequired.Value;

    private Node Message(Slot? content)
    {
        var message = Div(Splat(Attributes, "nwui-version-notice"));
        if (content is not null)
        {
            message.Add(content);
        }
        else
        {
            message.Add("A new version is online. ", Button(Type("button"), "Reload", OnClick(AppVersion.Reload)));
        }

        return message;
    }
}
