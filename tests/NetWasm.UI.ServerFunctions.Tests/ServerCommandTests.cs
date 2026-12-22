using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using NetWasm.UI.Data;
using NetWasm.UI.Testing;
using static NetWasm.UI.Html;

namespace NetWasm.UI.ServerFunctions.Tests;

/// <summary>Commands: bodies in both formats, every method, CSRF, validation, conflicts and invalidation, on both hosts.</summary>
public sealed class ServerCommandTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public void Default_IDs_methods_and_invalidation_tables_are_resolved_at_build_time()
    {
        Assert.Equal("notes-api.list", NotesApiOperations.ListAsync.Id);
        Assert.True(NotesApiOperations.ListAsync.IsQuery);
        Assert.Equal("/api/fn/notes-api.list", NotesApiOperations.ListAsync.Route);

        Assert.Equal("notes-api.create", NotesApiOperations.CreateAsync.Id);
        Assert.Equal(ServerMethod.Post, NotesApiOperations.CreateAsync.Method);
        Assert.False(NotesApiOperations.CreateAsync.Idempotent);
        Assert.True(NotesApiOperations.CreateAsync.HasBody);
        Assert.Equal(["notes-api.list"], NotesApiOperations.CreateAsync.Invalidates);

        Assert.Equal(ServerMethod.Put, NotesApiOperations.UpdateAsync.Method);
        Assert.True(NotesApiOperations.UpdateAsync.Idempotent);
        Assert.Equal(["notes-api.list", "notes-api.get"], NotesApiOperations.UpdateAsync.Invalidates);

        Assert.Equal(ServerMethod.Patch, NotesApiOperations.RenameAsync.Method);
        Assert.False(NotesApiOperations.RenameAsync.Idempotent);

        Assert.Equal(ServerMethod.Delete, NotesApiOperations.DeleteAsync.Method);
        Assert.True(NotesApiOperations.DeleteAsync.Idempotent);
        Assert.False(NotesApiOperations.DeleteAsync.HasBody);
        Assert.Equal(["notes-api.list", "notes-api.get", "weather.forecast.v1"], NotesApiOperations.DeleteAsync.Invalidates);

        // GET and PUT and DELETE share a path; the method is part of the signature.
        Assert.Equal(NotesApiOperations.GetAsync.Route, NotesApiOperations.DeleteAsync.Route);
        Assert.NotEqual(NotesApiOperations.GetAsync.Signature, NotesApiOperations.DeleteAsync.Signature);
        Assert.Empty(NotesApiOperations.ClearAsync.Invalidates);
    }

    [Fact]
    public void Flattened_filters_are_part_of_the_query_key()
    {
        var api = new NotesApi(new Calls());
        var all = api.ListRequest(new NoteFilter()).Key;
        var todo = api.ListRequest(new NoteFilter { Kind = NoteKind.Todo }).Key;

        Assert.Equal("notes-api.list", all.Operation);
        Assert.Equal(all, api.ListRequest(new NoteFilter()).Key);
        Assert.NotEqual(all, todo);
        Assert.NotEqual(todo, api.ListRequest(new NoteFilter { Kind = NoteKind.Todo, Since = new DateTime(2025, 1, 2) }).Key);
        Assert.Null(api.ListRequest(new NoteFilter()).Transfer);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Commands_round_trip_in_both_formats_on_both_hosts(bool wasi, bool messagePack)
    {
        await using var server = wasi ? null : await TestApp.StartAsync();
        var host = wasi ? Host(new NotesApi(new Calls())) : null;
        var api = Client<INotesApi>(server, host, messagePack ? static s => s.AddServerClient<INotesApi>(o => o.UseMessagePack()) : static s => s.AddServerClient<INotesApi>());

        var created = await api.CreateAsync(new EditNote("Eggs", NoteKind.Plain, 0, [new NoteTag("food")]), None);
        Assert.Equal(new Note(2, "Eggs", NoteKind.Plain, 1), created);

        var updated = await api.UpdateAsync(2, new EditNote("Eggs!", NoteKind.Todo, 1), None);
        Assert.Equal(new Note(2, "Eggs!", NoteKind.Todo, 2), updated);
        Assert.Equal(updated, await api.GetAsync(2, None));

        var tag = Guid.NewGuid();
        Assert.Equal("2:a b&c:" + tag.ToString("N"), await api.RenameAsync(2, "a b&c", tag, None));

        Assert.Equal([1, 2], (await api.ListAsync(new NoteFilter(), None)).Select(static n => n.Id));
        Assert.Equal([1], (await api.ListAsync(new NoteFilter { Take = 1 }, None)).Select(static n => n.Id));
        var since = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Assert.Equal([2], (await api.ListAsync(new NoteFilter { Text = "Eggs", Kind = NoteKind.Todo, Since = since }, None)).Select(static n => n.Id));

        await api.DeleteAsync(1, None);
        Assert.Null(await api.GetAsync(1, None));

        await api.ClearAsync(None);
        Assert.Empty(await api.ListAsync(new NoteFilter(), None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stale_version_is_a_conflict_and_invalid_bodies_are_refused(bool wasi)
    {
        await using var server = wasi ? null : await TestApp.StartAsync();
        var host = wasi ? Host(new NotesApi(new Calls())) : null;
        var api = Client<INotesApi>(server, host, static s => s.AddServerClient<INotesApi>());

        await api.UpdateAsync(1, new EditNote("Oat milk", NoteKind.Todo, 1), None);
        var conflict = await Assert.ThrowsAsync<ServerConflictException>(() => api.UpdateAsync(1, new EditNote("Soy milk", NoteKind.Todo, 1), None));
        Assert.Equal(ServerFunctionError.Conflict, conflict.Error);
        Assert.Equal(409, conflict.StatusCode);
        Assert.Contains("Someone else changed this note", conflict.Message);
        Assert.Equal("Oat milk", (await api.GetAsync(1, None))!.Text);

        var empty = await Assert.ThrowsAsync<ServerFunctionException>(() => api.CreateAsync(new EditNote("", NoteKind.Plain, 0), None));
        Assert.Equal(ServerFunctionError.InvalidArgument, empty.Error);
        Assert.Contains("EditNote.Text", empty.Message);

        var tooLong = await Assert.ThrowsAsync<ServerFunctionException>(() => api.CreateAsync(new EditNote(new string('x', 21), NoteKind.Plain, 0), None));
        Assert.Equal(ServerFunctionError.InvalidArgument, tooLong.Error);

        var nested = await Assert.ThrowsAsync<ServerFunctionException>(() => api.CreateAsync(new EditNote("Tea", NoteKind.Plain, 0, [new NoteTag("ok"), new NoteTag("too long")]), None));
        Assert.Equal(ServerFunctionError.InvalidArgument, nested.Error);
        Assert.Contains("NoteTag.Name", nested.Message);

        Assert.Single(await api.ListAsync(new NoteFilter(), None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commands_need_the_contract_header_and_a_JSON_or_MessagePack_body_within_the_limit(bool wasi)
    {
        await using var server = wasi ? null : await TestApp.StartAsync(notes: static o => o.AllowAnonymous().MaxRequestBodySize = 200);
        var host = wasi ? Host(new NotesApi(new Calls()), static o => o.AllowAnonymous().MaxRequestBodySize = 200) : null;
        using var http = server?.Http();

        async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Response)> Send(HttpMethod method, string url, string? body, string? type, bool header = true)
        {
            using var request = new HttpRequestMessage(method, new Uri(new Uri("http://localhost/"), url));
            if (header)
            {
                var operation = url.Contains("create", StringComparison.Ordinal) ? NotesApiOperations.CreateAsync : (ServerOperation)NotesApiOperations.DeleteAsync;
                request.Headers.Add(ServerOperation.SignatureHeader, operation.Signature);
            }

            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8);
                request.Content.Headers.ContentType = type is null ? null : MediaTypeHeaderValue.Parse(type);
            }

            var response = wasi ? (await host!.TryHandleAsync(request))! : await http!.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(), response);
        }

        const string Create = "/api/fn/notes-api.create";
        const string Tea = """{"note":{"text":"Tea","kind":0,"version":0}}""";

        var (status, body, response) = await Send(HttpMethod.Post, Create, Tea, "application/json", header: false);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(ServerOperation.SignatureHeader, body);

        (status, _, _) = await Send(HttpMethod.Post, Create, "note=Tea", "application/x-www-form-urlencoded");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        (status, _, _) = await Send(HttpMethod.Post, Create, Tea, "text/plain");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
        (status, _, _) = await Send(HttpMethod.Post, Create, Tea, null);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);

        (status, _, _) = await Send(HttpMethod.Post, Create, """{"note":{"text":"Tea","kind":0,"version":0,"tags":[""" + string.Join(",", Enumerable.Repeat("""{"name":"x"}""", 20)) + "]}}", "application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status);

        (status, _, _) = await Send(HttpMethod.Post, Create, "{\"note\":", "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, status);

        (status, body, response) = await Send(HttpMethod.Post, Create, Tea, "application/json; charset=utf-8");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"text\":\"Tea\"", body);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());

        // On ASP.NET Core, routing answers a method no endpoint serves: here the app's /api fallback (404).
        (status, _, response) = await Send(HttpMethod.Get, Create, null, null);
        Assert.Equal(wasi ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.NotFound, status);
        if (wasi)
        {
            Assert.Equal("POST", string.Join(", ", response.Content.Headers.Allow));
        }

        (status, _, _) = await Send(HttpMethod.Delete, "/api/notes/1", null, null, header: false);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        (status, body, _) = await Send(HttpMethod.Delete, "/api/notes/1", null, null);
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Empty(body);

        (status, _, response) = await Send(HttpMethod.Post, "/api/notes/1", null, null);
        Assert.Equal(wasi ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.NotFound, status);
        if (wasi)
        {
            Assert.Equal(["DELETE", "GET", "PUT"], response.Content.Headers.Allow.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Command_helpers_track_pending_results_and_conflicts(bool messagePack)
    {
        var host = Host(new NotesApi(new Calls()));
        var api = Client<INotesApi>(null, host, messagePack ? static s => s.AddServerClient<INotesApi>(o => o.UseMessagePack()) : static s => s.AddServerClient<INotesApi>());

        var update = api.UpdateCommand();
        Assert.True(await update.RunAsync((1, new EditNote("Oat milk", NoteKind.Todo, 1))));
        Assert.Equal(2, update.Result!.Version);
        Assert.Null(update.Error);

        Assert.False(await update.RunAsync((1, new EditNote("Soy milk", NoteKind.Todo, 1))));
        Assert.False(update.Pending);
        Assert.Equal(ServerFunctionError.Conflict, Assert.IsType<ServerConflictException>(update.Error).Error);

        var clear = api.ClearCommand();
        Assert.True(await clear.RunAsync());
        Assert.Empty(await api.ListAsync(new NoteFilter(), None));
    }

    [Fact]
    public async Task A_command_refetches_the_active_queries_it_invalidates_in_its_own_and_other_contracts()
    {
        var calls = new Calls();
        var host = Host(new NotesApi(calls), weather: new WeatherApi(calls));
        var http = new HttpClient(new HostHandler(host, null)) { BaseAddress = new Uri("http://localhost/") };

        using var renderer = TestRenderer.Render(new Lambda(static () => P("probe")));
        App.Unmount();
        var builder = new NetWasmAppBuilder("http://localhost/");
        builder.AddQueries();
        builder.Services.Add(http);
        builder.Services.AddServerClient<INotesApi>();
        builder.Services.AddServerClient<IWeatherApi>();
        var app = builder.Build();
        try
        {
            INotesApi api = null!;
            Query<Note[]> all = null!, todo = null!;
            Query<WeatherForecast[]> weather = null!;
            Query<Note?> first = null!;
            app.Mount(new Lambda(() =>
            {
                api = Inject<INotesApi>();
                all = api.ListQuery(new NoteFilter());
                todo = api.ListQuery(new NoteFilter { Kind = NoteKind.Todo });
                first = api.GetQuery(1);
                weather = Inject<IWeatherApi>().GetForecastQuery();
                return P("notes");
            }));

            await Until(() => all.Peek() is not null && todo.Peek() is not null && first.Peek() is not null && weather.Peek() is not null);
            Assert.Equal(2, calls[nameof(INotesApi.ListAsync)]);

            // Same contract: every variant of notes-api.list loads again, notes-api.get and the weather do not.
            await api.CreateAsync(new EditNote("Eggs", NoteKind.Plain, 0), None);
            await Until(() => all.Peek()!.Length == 2);
            await Until(() => calls[nameof(INotesApi.ListAsync)] == 4);
            Assert.Equal(1, calls[nameof(INotesApi.GetAsync)]);
            Assert.Equal(1, calls[nameof(IWeatherApi.GetForecastAsync)]);

            // A command with a body sent through the generated helper invalidates too.
            Assert.True(await api.UpdateCommand().RunAsync((1, new EditNote("Oat milk", NoteKind.Todo, 1))));
            await Until(() => first.Peek()!.Text == "Oat milk");

            // Another contract: [Invalidates(typeof(IWeatherApi))] refetches its queries.
            await api.DeleteAsync(2, None);
            await Until(() => calls[nameof(IWeatherApi.GetForecastAsync)] == 2);
            await Until(() => all.Peek()!.Length == 1);

            // A failed command invalidates nothing.
            var lists = calls[nameof(INotesApi.ListAsync)];
            await Assert.ThrowsAsync<ServerConflictException>(() => api.UpdateAsync(1, new EditNote("x", NoteKind.Todo, 1), None));
            await Task.Delay(50);
            Assert.Equal(lists, calls[nameof(INotesApi.ListAsync)]);
        }
        finally
        {
            app.Stop();
        }
    }

    private static ServerFunctionHost Host(NotesApi notes, Action<ServerServiceOptions>? options = null, WeatherApi? weather = null)
    {
        var host = new ServerFunctionHost();
        host.Add<INotesApi, NotesApi>(() => notes, options ?? (static o => o.AllowAnonymous()));
        host.Add<IWeatherApi, WeatherApi>(() => weather ?? new WeatherApi(new Calls()), static o => o.AllowAnonymous());
        return host;
    }

    private static T Client<T>(TestApp? server, ServerFunctionHost? host, Action<NetWasmAppServices> register)
        where T : class
    {
        var http = host is not null ? new HttpClient(new HostHandler(host, null)) : server!.Http();
        http.BaseAddress = new Uri("http://localhost/");
        return ClientApp.Resolve<T>(services =>
        {
            services.Add(http);
            register(services);
        });
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class Lambda(Func<Node> build) : Component
    {
        protected override Node Build() => build();
    }

    private sealed class HostHandler(ServerFunctionHost host, ClaimsPrincipal? user) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await host.TryHandleAsync(request, user, cancellationToken) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
