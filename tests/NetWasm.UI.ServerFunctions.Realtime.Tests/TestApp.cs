using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetWasm.UI.Realtime;

namespace NetWasm.UI.ServerFunctions.Realtime.Tests;

/// <summary>
/// An ASP.NET Core app on a TestServer with the orders contract, the realtime endpoint partitioned by tenant, server
/// invalidation, and header authentication (user, tenant).
/// </summary>
internal sealed class TestApp : IAsyncDisposable
{
    public const string UserHeader = "X-User";
    public const string TenantHeader = "X-Tenant";

    private TestApp(WebApplication app) => App = app;

    public WebApplication App { get; }

    public RealtimeHub Hub => App.Services.GetRequiredService<RealtimeHub>();

    public OrderStore Store => App.Services.GetRequiredService<OrderStore>();

    public IServerInvalidator Invalidator => App.Services.GetRequiredService<IServerInvalidator>();

    public static async Task<TestApp> StartAsync(bool invalidation = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        builder.Services.AddAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<OrderStore>();
        builder.Services.AddRealtime(static o => o.RequireAuthorization().PartitionBy(static c => c.User.FindFirst("tenant")?.Value));
        builder.Services.AddServerService<IOrdersApi, OrdersApi>(static o => o.RequireAuthorization());
        if (invalidation)
        {
            builder.Services.AddServerInvalidation();
        }

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRealtime();
        app.MapServerFunctions();
        await app.StartAsync();
        return new TestApp(app);
    }

    public HttpClient Http(string user, string tenant)
    {
        var http = App.GetTestClient();
        http.DefaultRequestHeaders.Add(UserHeader, user);
        http.DefaultRequestHeaders.Add(TenantHeader, tenant);
        return http;
    }

    /// <summary>Opens the event stream of <paramref name="user"/> in <paramref name="tenant"/> and reads its hello.</summary>
    public async Task<Stream> ConnectAsync(string user, string tenant)
    {
        var http = Http(user, tenant);
        var response = await http.GetAsync("/_nwui/live", HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var stream = new Stream(response, new StreamReader(await response.Content.ReadAsStreamAsync()));
        var hello = await stream.NextAsync();
        Assert.Equal("nwui-hello", hello.Event);
        stream.Id = hello.Data;
        return stream;
    }

    /// <summary>Calls a command over HTTP as a browser app does, naming its realtime <paramref name="connection"/>.</summary>
    public async Task CommandAsync(HttpClient http, ServerOperation operation, string body, string? connection = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, operation.Route) { Content = new StringContent(body, Encoding.UTF8) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(ServerOperation.SignatureHeader, operation.Signature);
        if (connection is not null)
        {
            request.Headers.Add(ServerInvalidation.ConnectionHeader, connection);
        }

        using var response = await http.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync());
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }

    /// <summary>A Server-Sent Events stream: reads events, skipping heartbeats.</summary>
    internal sealed class Stream(HttpResponseMessage response, StreamReader reader) : IDisposable
    {
        public string Id { get; set; } = "";

        public async Task<(string? Event, string Data)> NextAsync(int timeoutMs = 5000)
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            string? name = null;
            string? data = null;
            while (true)
            {
                var line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
                if (line.Length == 0)
                {
                    if (data is not null)
                    {
                        return (name, data);
                    }

                    continue;
                }

                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    name = line[7..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data = line[6..];
                }
            }
        }

        /// <summary>The next event's envelope (<c>id|signature|payload</c>), as the browser transport passes it on.</summary>
        public async Task<string> NextEnvelopeAsync() => (await NextAsync()).Data;

        /// <summary>The next event, as <c>id|payload</c>.</summary>
        public async Task<string> NextEventAsync()
        {
            var parts = (await NextEnvelopeAsync()).Split('|', 3);
            return parts[0] + "|" + parts[2];
        }

        public void Dispose()
        {
            reader.Dispose();
            response.Dispose();
        }
    }
}

internal sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Header";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[TestApp.UserHeader].ToString();
        if (user.Length == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user) };
        if (Request.Headers[TestApp.TenantHeader].ToString() is { Length: > 0 } tenant)
        {
            claims.Add(new Claim("tenant", tenant));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
