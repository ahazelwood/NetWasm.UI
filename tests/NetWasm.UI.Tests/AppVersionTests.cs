using NetWasm.UI.Reactive;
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
