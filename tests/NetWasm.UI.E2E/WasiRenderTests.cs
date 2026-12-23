namespace NetWasm.UI.E2E;

/// <summary>
/// Server renders in a NetWasm wasi:http component share one global render state (NetWasm has no AsyncLocal), so
/// renders that overlap inside an instance must still each see only their own (docs/ssr.md, "NetWasm servers under
/// wasmtime serve"). <c>tests/NetWasm.UI.WasiRender</c> runs the renders and checks their HTML and transfer
/// state; it answers <c>ok</c>, or <c>fail</c> and what leaked.
/// </summary>
[Collection(WasiRenderCollection.Name)]
public sealed class WasiRenderTests(WasiRenderServerFixture app) : IAsyncLifetime
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public Task InitializeAsync() => app.StartAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Renders_that_overlap_in_one_instance_each_keep_their_own_state()
    {
        // 16 renders started at once, each with its own user, keyed resource, query, render-local value and a child
        // that mounts after a load: they overlap across their awaits.
        Assert.Equal("ok", await GetAsync("/interleave?n=16&ms=20"));
    }

    [Fact]
    public async Task Loads_of_a_timed_out_render_do_not_reach_the_next_render()
    {
        Assert.Equal("ok", await GetAsync("/late?ms=200"));
    }

    [Fact]
    public async Task Concurrent_requests_each_render_their_own_state()
    {
        var replies = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => GetAsync($"/render?user=[c{i}]&ms=30")));
        Assert.All(replies, reply => Assert.Equal("ok", reply));
    }

    [Fact]
    public async Task Requests_on_a_reused_instance_render_their_own_state()
    {
        // wasmtime serve reuses an instance for later requests once its previous one has finished.
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal("ok", await GetAsync($"/render?user=[s{i}]&ms=1"));
        }
    }

    private Task<string> GetAsync(string path) => Http.GetStringAsync(app.BaseUrl + path);
}
