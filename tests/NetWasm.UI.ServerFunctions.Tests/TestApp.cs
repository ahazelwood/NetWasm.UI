using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetWasm.UI.Testing;

namespace NetWasm.UI.ServerFunctions.Tests;

/// <summary>An ASP.NET Core app on a TestServer with the test contracts, header authentication and a 404 API fallback.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    public const string UserHeader = "X-User";
    public const string RoleHeader = "X-Role";

    private TestApp(WebApplication app, LogSink logs)
    {
        App = app;
        Logs = logs;
    }

    public WebApplication App { get; }

    public LogSink Logs { get; }

    public Calls Calls => App.Services.GetRequiredService<Calls>();

    public static async Task<TestApp> StartAsync(string? pathBase = null, bool messagePack = false, Action<IServiceCollection>? configure = null, Action<ServerServiceOptions>? profile = null, Action<ServerServiceOptions>? notes = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        var logs = new LogSink();
        builder.Logging.ClearProviders().AddProvider(logs);
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        builder.Services.AddAuthorization(options => options.AddPolicy("staff", policy => policy.RequireRole("staff")));
        builder.Services.AddSingleton<Calls>();
        if (messagePack)
        {
            builder.Services.AddServerService<IWeatherApi, WeatherApi>(options => options.AllowAnonymous().UseMessagePack());
        }
        else
        {
            builder.Services.AddServerService<IWeatherApi, WeatherApi>(options => options.AllowAnonymous());
        }
        builder.Services.AddServerService<IOrdersApi, OrdersApi>(options => options.RequireAuthorization("staff"));
        builder.Services.AddServerService<IProfileApi, ProfileApi>(profile ?? (static options => options.RequireAuthorization()));
        builder.Services.AddSingleton<NotesApi>();
        builder.Services.AddServerService<INotesApi, NotesApi>(notes ?? (static options => options.AllowAnonymous()));
        configure?.Invoke(builder.Services);

        var app = builder.Build();
        if (pathBase is not null)
        {
            app.UsePathBase(pathBase);
        }

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapServerFunctions();
        app.MapFallback("/api/{**path}", () => Results.NotFound());
        await app.StartAsync();
        return new TestApp(app, logs);
    }

    /// <summary>An HTTP client for the server, signed in as <paramref name="user"/> with <paramref name="roles"/>.</summary>
    public HttpClient Http(string? user = null, params string[] roles)
    {
        var http = App.GetTestClient();
        if (user is not null)
        {
            http.DefaultRequestHeaders.Add(UserHeader, user);
            foreach (var role in roles)
            {
                http.DefaultRequestHeaders.Add(RoleHeader, role);
            }
        }

        return http;
    }

    /// <summary>Resolves <typeparamref name="T"/> in a request scope, as a server-rendered component would, for a request by <paramref name="user"/>.</summary>
    public (T Service, IServiceScope Scope) Direct<T>(string? user = null, params string[] roles)
        where T : notnull
    {
        var scope = App.Services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = HeaderAuthentication.Principal(user, roles) };
        scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
        return (scope.ServiceProvider.GetRequiredService<T>(), scope);
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }
}

internal sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Header";

    public static ClaimsPrincipal Principal(string? user, IEnumerable<string> roles)
    {
        if (user is null)
        {
            return new ClaimsPrincipal(new ClaimsIdentity());
        }

        var claims = new List<Claim> { new(ClaimTypes.Name, user) };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[TestApp.UserHeader].ToString();
        if (user.Length == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var principal = Principal(user, Request.Headers[TestApp.RoleHeader].Select(static r => r!));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

internal sealed class LogSink : ILoggerProvider
{
    private readonly List<(string Category, string Message, Exception? Exception)> entries = [];

    public IReadOnlyList<(string Category, string Message, Exception? Exception)> Entries
    {
        get
        {
            lock (entries)
            {
                return entries.ToArray();
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(LogSink sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (sink.entries)
                {
                    sink.entries.Add((category, formatter(state, exception), exception));
                }
            }
        }
    }
}

/// <summary>Resolves app services the way a browser app's components do.</summary>
internal static class ClientApp
{
    public static T Resolve<T>(Action<NetWasmAppServices> configure, string baseUri = "http://localhost/")
        where T : class
    {
        T? resolved = null;
        Run<T>(configure, baseUri, service =>
        {
            resolved = service;
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
        return resolved!;
    }

    /// <summary>Starts an app, resolves <typeparamref name="T"/> and runs <paramref name="use"/> before the app stops.</summary>
    public static async Task Run<T>(Action<NetWasmAppServices> configure, string baseUri, Func<T, Task> use)
        where T : class
    {
        // The test renderer installs the fake DOM the app mounts into; unmount its root so the app can take "#app".
        using var renderer = TestRenderer.Render(new Probe(static () => { }));
        App.Unmount();

        var builder = new NetWasmAppBuilder(baseUri);
        configure(builder.Services);
        T? resolved = null;
        var app = builder.Build();
        try
        {
            app.Mount(new Probe(() => resolved = Html.Inject<T>()));
            await use(resolved!);
        }
        finally
        {
            // Proxies resolved by Resolve keep working: the app borrows a registered HttpClient and never disposes it.
            app.Stop();
        }
    }

    private sealed class Probe(Action build) : Component
    {
        protected override Node Build()
        {
            build();
            return Html.P("probe");
        }
    }
}
