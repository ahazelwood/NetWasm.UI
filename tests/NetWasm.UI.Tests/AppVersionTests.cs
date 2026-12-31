using NetWasm.UI.Dom;
using NetWasm.UI.Reactive;
using NetWasm.UI.Routing;
using NetWasm.UI.Server;
using static NetWasm.UI.Html;

namespace NetWasm.UI.Tests;

/// <summary><see cref="AppVersion"/>: the notice of another version, in an app and in a server render.</summary>
public class AppVersionTests
{
    private sealed class Notice : Component
    {
        public IDisposable? Watch { get; private set; }

        protected override Node Build()
        {
            Watch = AppVersion.Watch(TimeSpan.FromMinutes(10));
            return Div(
                When(() => AppVersion.UpdateAvailable.Value, () => Button("Reload", OnClick(AppVersion.Reload))),
                When(() => AppVersion.UpdateRequired.Value, () => P("This version has ended.")));
        }
    }

    [Fact]
    public void A_notice_shows_once_another_version_is_online()
    {
        using var r = TestRenderer.Render(new Notice());
        Assert.NotNull(AppVersion.Current);
        Assert.Equal("1.0.0", AppVersion.Name);
        Assert.Empty(r.FindAll("button"));

        r.DeployNewVersion();
        Assert.Empty(r.FindAll("p"));
        r.Click(r.Find("button"));
        Assert.Equal(1, r.Reloads);

        r.DeployNewVersion(required: true);
        Assert.Single(r.FindAll("p"));
    }

    [Fact]
    public async Task A_disposed_watch_reports_nothing_and_a_check_still_does()
    {
        var notice = new Notice();
        using var r = TestRenderer.Render(notice);
        Assert.False(await AppVersion.CheckAsync());

        notice.Watch!.Dispose();
        r.DeployNewVersion();
        Assert.False(AppVersion.UpdateAvailable.Value);

        Assert.True(await AppVersion.CheckAsync());
        Assert.True(AppVersion.UpdateAvailable.Value);
        Assert.False(AppVersion.UpdateRequired.Value);
    }

    [Fact]
    public void An_app_reloads_itself_once_for_a_version()
    {
        using var r = TestRenderer.Render(new Notice());
        Assert.False(AppVersion.TryAutoReload());

        r.DeployNewVersion();
        Assert.True(AppVersion.TryAutoReload());
        Assert.False(AppVersion.TryAutoReload());
        Assert.Equal(1, r.Reloads);
    }

    [Fact]
    public void Each_deployment_reloads_an_app_once()
    {
        using var r = TestRenderer.Render(new Notice());
        r.DeployNewVersion();
        Assert.True(AppVersion.TryAutoReload());
        r.DeployNewVersion();
        Assert.True(AppVersion.TryAutoReload());
        Assert.False(AppVersion.TryAutoReload());
    }

    private sealed class Plain : Component
    {
        protected override Node Build() => P("plain");
    }

    // An event handler has nothing that would ever stop it.
    [Fact]
    public void A_watch_that_nothing_can_stop_never_starts()
    {
        using var r = TestRenderer.Render(new Plain());
        Assert.Throws<InvalidOperationException>(() => AppVersion.Watch());
        r.DeployNewVersion();
        Assert.False(AppVersion.UpdateAvailable.Value);
    }

    // A test must not see the new version of the one before, and a check must reach its own app.
    [Fact]
    public async Task Each_rendered_app_starts_without_an_update()
    {
        for (var i = 0; i < 2; i++)
        {
            using var r = TestRenderer.Render(new Plain());
            Assert.False(AppVersion.UpdateAvailable.Value);
            Assert.False(AppVersion.UpdateRequired.Value);
            r.DeployNewVersion(required: true);
            Assert.True(await AppVersion.CheckAsync());
            Assert.True(AppVersion.UpdateRequired.Value);
        }
    }

    [Fact]
    public void A_retry_reloads_for_another_version_and_else_goes_on()
    {
        using var r = TestRenderer.Render(new Plain());
        var retries = 0;
        AppVersion.ReloadOr(() => retries++);
        Assert.Equal((1, 0), (retries, r.Reloads));

        r.DeployNewVersion();
        AppVersion.ReloadOr(() => retries++);
        Assert.Equal((1, 1), (retries, r.Reloads));
        Assert.True(AppVersion.UpdateAvailable.Value);
        Assert.Throws<ArgumentNullException>(() => AppVersion.ReloadOr(null!));
    }

    private sealed class Panels : Component
    {
        public Signal<bool> Open { get; } = new(true);

        public List<string> Ran { get; } = [];

        protected override Node Build() => Div(
            ErrorBoundary(
                () => Button(Id("broken"), "Retry", OnClick(() =>
                    AppVersion.ReloadOr(() => throw new InvalidOperationException("still broken")))),
                e => P(Id("caught"), e.Exception.Message)),
            When(() => Open.Value, () => Button(Id("retry"), "Retry", OnClick(() => AppVersion.ReloadOr(() => Ran.Add("retry"))))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_waiting_retry_goes_on_after_an_answer_and_after_none(bool told)
    {
        var panels = new Panels();
        using var r = TestRenderer.Render(panels);
        var host = (FakeDomHost)Renderer.VersionHost!;
        host.HoldsVersion = true;
        // Both orders: one that fails keeps nothing from the other, and its error goes to the boundary around it.
        r.Click(r.Find("#retry"));
        r.Click(r.Find("#broken"));
        r.Click(r.Find("#retry"));
        Assert.Empty(panels.Ran);

        host.AnswerVersion(told);
        Assert.Equal(["retry", "retry"], panels.Ran);
        Assert.Equal("still broken", r.Find("#caught").Text);
        host.AnswerVersion(told);
        Assert.Equal(2, panels.Ran.Count);
        Assert.Equal(0, r.Reloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_retry_whose_view_is_gone_does_nothing(bool deployed)
    {
        var panels = new Panels();
        using var r = TestRenderer.Render(panels);
        var host = (FakeDomHost)Renderer.VersionHost!;
        host.HoldsVersion = true;
        r.Click(r.Find("#retry"));
        panels.Open.Value = false;
        if (deployed)
        {
            r.DeployNewVersion();
        }

        host.AnswerVersion();
        Assert.Empty(panels.Ran);
        Assert.Equal(0, r.Reloads);
    }

    private sealed class Early : Component
    {
        private readonly IReadOnlySignal<bool> update = AppVersion.UpdateAvailable;

        protected override Node Build()
        {
            AppVersion.Watch();
            return P(Text(() => update.Value ? "new" : "current"));
        }
    }

    // Twice: a renderer that was disposed must not leave its signals to the next one either.
    [Fact]
    public void A_component_may_take_the_signal_before_it_is_rendered()
    {
        for (var i = 0; i < 2; i++)
        {
            using var r = TestRenderer.Render(new Early());
            Assert.Equal("current", r.Find("p").Text);
            r.DeployNewVersion();
            Assert.Equal("new", r.Find("p").Text);
        }
    }

    [Fact]
    public void The_notice_control_shows_its_own_message_or_the_apps()
    {
        var page = new AssetTemplates.Notices();
        using var r = TestRenderer.Render(page);
        // Known to a screen reader before there is a message, and empty.
        Assert.Equal(2, r.FindAll("[role=status]").Count);
        Assert.Empty(r.FindAll(".nwui-version-notice"));

        r.DeployNewVersion();
        var notices = r.FindAll(".nwui-version-notice");
        Assert.Equal("A new version is online. Reload", notices[0].Text);
        Assert.Contains("Version 2 is here", r.Find("#own.toast").Text, StringComparison.Ordinal);
        page.Count.Value = 3;
        Assert.Contains("Version 3 is here", r.Find("#own").Text, StringComparison.Ordinal);
        r.Click(notices[0].Find("button"));
        r.Click(r.Find("#now"));
        Assert.Equal(2, r.Reloads);
    }

    [Fact]
    public void The_notice_control_has_another_message_once_the_version_has_ended()
    {
        using var r = TestRenderer.Render(new AssetTemplates.Notices());
        r.DeployNewVersion();
        r.DeployNewVersion(required: true);
        // Without one, the first message stays.
        Assert.Equal("A new version is online. Reload", r.FindAll(".nwui-version-notice")[0].Text);
        Assert.Equal("Please update to go on.", r.Find("#own.toast").Text.Trim());
        Assert.Empty(r.FindAll("#now"));

        r.DeployNewVersion();
        Assert.Empty(r.FindAll("#ended"));
        Assert.Single(r.FindAll("#now"));
    }

    [Fact]
    public void The_notice_control_asks_every_hour_by_default() =>
        Assert.Equal(TimeSpan.FromHours(1), new VersionNotice().Interval);

    [Fact]
    public void A_user_can_put_the_notice_off()
    {
        using var r = TestRenderer.Render(new AssetTemplates.NoticeLater());
        r.DeployNewVersion();
        Assert.Contains("A new version is online.", r.Find(".nwui-version-notice").Text, StringComparison.Ordinal);
        Assert.Empty(r.FindAll(".nwui-version-notice[hidden]"));
        r.Click(r.Find("#later"));
        Assert.Single(r.FindAll(".nwui-version-notice[hidden]"));
        r.DeployNewVersion();
        Assert.Single(r.FindAll(".nwui-version-notice[hidden]"));

        // Parts of the app may fail now, so it is shown again.
        r.DeployNewVersion(required: true);
        Assert.Single(r.FindAll(".nwui-version-notice"));
        Assert.Empty(r.FindAll(".nwui-version-notice[hidden]"));
        Assert.Equal(0, r.Reloads);
    }

    [Fact]
    public async Task The_notice_control_is_empty_in_a_server_render()
    {
        var html = (await ServerRenderer.RenderAsync(() => new VersionNotice())).Html;
        Assert.Contains("role=\"status\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("nwui-version-notice", html, StringComparison.Ordinal);
    }

    private sealed class Retrying : Component
    {
        protected override Node Build()
        {
            var text = "waiting";
            AppVersion.ReloadOr(() => text = "went on");
            return P(text);
        }
    }

    [Fact]
    public async Task A_retry_where_no_version_is_known_goes_on_at_once() =>
        Assert.Contains("went on", (await ServerRenderer.RenderAsync(() => new Retrying())).Html, StringComparison.Ordinal);

    private sealed class States : Component
    {
        public List<(bool Available, bool Required)> Seen { get; } = [];

        protected override Node Build()
        {
            _ = new Effect(() => Seen.Add((AppVersion.UpdateAvailable.Value, AppVersion.UpdateRequired.Value)));
            return P("states");
        }
    }

    [Fact]
    public async Task Both_signals_change_in_one_update()
    {
        var states = new States();
        using var r = TestRenderer.Render(states);
        r.DeployNewVersion(required: true);
        Assert.True(await AppVersion.CheckAsync());
        Assert.Equal(new[] { (false, false), (true, true) }, states.Seen);
    }

    private sealed class Two : Component
    {
        public IDisposable? Second { get; private set; }

        protected override Node Build()
        {
            var off = AppVersion.Watch();
            Second = off;
            _ = new Effect(() =>
            {
                if (AppVersion.UpdateAvailable.Value)
                {
                    off.Dispose();
                    off.Dispose();
                }
            });
            return P("two");
        }
    }

    [Fact]
    public async Task A_watch_can_be_stopped_twice_and_from_what_it_reports()
    {
        var two = new Two();
        using var r = TestRenderer.Render(two);
        r.DeployNewVersion();
        Assert.True(await AppVersion.CheckAsync());
        two.Second!.Dispose();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    [InlineData(25 * 24 * 60 * 60)]
    public void An_interval_outside_a_minute_to_24_days_is_refused(int seconds)
    {
        using var r = TestRenderer.Render(new Notice());
        Assert.Throws<ArgumentOutOfRangeException>(() => AppVersion.Watch(TimeSpan.FromSeconds(seconds)));
    }

    // Copied into docs/deployment.md, "Tell the user about a new version".
    private sealed class ReloadsOnTheNextPage : Component
    {
        protected override Node Build()
        {
            Router.Install(new MemoryHistory("/a"));
            AppVersion.Watch();
            var page = new Computed<string>(() => Router.Current!.PathName);
            _ = new Effect(() =>
            {
                _ = page.Value;
                AppVersion.TryAutoReload();
            });
            return P("page");
        }
    }

    [Fact]
    public void An_app_can_reload_when_the_user_goes_to_another_page()
    {
        using var r = TestRenderer.Render(new ReloadsOnTheNextPage());
        var router = Router.Current!;
        router.Navigate("/b");
        Assert.Equal(0, r.Reloads);     // no other version

        r.DeployNewVersion();
        router.Navigate("/b?sort=name");
        Assert.Equal(0, r.Reloads);     // the same page

        router.Navigate("/c");
        router.Navigate("/d");
        Assert.Equal(1, r.Reloads);
    }

    private sealed class OnServer : Component
    {
        protected override Node Build()
        {
            AppVersion.Watch();
            AppVersion.Reload();
            return P((AppVersion.Current ?? "none") + " " + (AppVersion.Name ?? "unnamed") + " " + AppVersion.TryAutoReload() + " " + AppVersion.CheckAsync().Result);
        }
    }

    [Fact]
    public async Task A_server_render_has_no_version()
    {
        var page = await ServerRenderer.RenderAsync(() => new OnServer());
        Assert.Contains("none unnamed False False", page.Html, StringComparison.Ordinal);
    }
}
