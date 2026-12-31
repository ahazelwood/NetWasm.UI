using System.Net.Http.Headers;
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
using NetWasm.UI.ServerFunctions;

namespace NetWasm.UI.Realtime.Tests;

public sealed record OrderUpdated(int Id, string Status) : IRealtimeEvent;

[RealtimeEvent("chat.message")]
public sealed record ChatMessage(string Room, string Text) : IRealtimeEvent;

public sealed record Marker(int N) : IRealtimeEvent;

/// <summary>An ASP.NET Core app on a TestServer with the realtime endpoint and header authentication (user, tenant).</summary>
internal sealed class TestApp : IAsyncDisposable
{
    public const string UserHeader = "X-User";
    public const string TenantHeader = "X-Tenant";

    private TestApp(WebApplication app) => App = app;

    public WebApplication App { get; }

    public RealtimeHub Hub => App.Services.GetRequiredService<RealtimeHub>();

    public IRealtimePublisher Publisher => App.Services.GetRequiredService<IRealtimePublisher>();

    public static async Task<TestApp> StartAsync(Action<RealtimeServerOptions> configure)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        builder.Services.AddAuthorization(options => options.AddPolicy("staff", policy => policy.RequireClaim("role", "staff")));
        builder.Services.AddRealtime(configure);

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRealtime();
        await app.StartAsync();
        return new TestApp(app);
    }

    public HttpClient Http(string? user = null, string? tenant = null, string? role = null)
    {
        var http = App.GetTestClient();
        if (user is not null)
        {
            http.DefaultRequestHeaders.Add(UserHeader, user);
        }

        if (tenant is not null)
        {
            http.DefaultRequestHeaders.Add(TenantHeader, tenant);
        }

        if (role is not null)
        {
            http.DefaultRequestHeaders.Add("X-Role", role);
        }

        return http;
    }

    /// <summary>Opens the event stream and reads its hello.</summary>
    public async Task<Stream> ConnectAsync(string? user = null, string? tenant = null, string query = "", string? role = null)
    {
        var http = Http(user, tenant, role);
        var response = await http.GetAsync("/_nwui/live" + query, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var stream = new Stream(response, new StreamReader(await response.Content.ReadAsStreamAsync()));
        var hello = await stream.NextAsync();
        Assert.Equal("nwui-hello", hello.Event);
        stream.Id = hello.Data;
        return stream;
    }

    /// <summary>POSTs a client publish of <paramref name="value"/>, as the browser transport does.</summary>
    public async Task<int> PublishAsync<T>(HttpClient http, T value, Audience to = default, string? connection = null, bool csrf = true, string contentType = "application/json", string? signature = null)
        where T : IRealtimeEvent
    {
        var type = Hub.Find(typeof(T))!;
        var body = new ByteArrayContent(type.Encode(value, contentType == "application/vnd.msgpack" ? ServerFormat.MessagePack : ServerFormat.Json)!);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/_nwui/live/publish") { Content = body };
        if (csrf)
        {
            request.Headers.Add("NwUi-Realtime", type.Id + "@" + (signature ?? type.Signature));
        }

        request.Headers.Add("NwUi-Realtime-To", to.ToString());
        if (connection is not null)
        {
            request.Headers.Add(RealtimeHub.ConnectionHeader, connection);
        }

        using var response = await http.SendAsync(request);
        return (int)response.StatusCode;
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

        /// <summary>Waits for a heartbeat, which has to be the next thing on the stream.</summary>
        public async Task NextHeartbeatAsync(int timeoutMs = 5000)
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            string line;
            do
            {
                line = await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
            }
            while (line.Length == 0);

            Assert.Equal(": hb", line);
        }

        /// <summary>The next event's envelope, as <c>id|payload</c> (the signature checked and dropped).</summary>
        public async Task<string> NextEventAsync(RealtimeHub hub)
        {
            var (_, data) = await NextAsync();
            var parts = data.Split('|', 3);
            Assert.Equal(hub.Find(parts[0])!.Signature, parts[1]);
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

        if (Request.Headers["X-Role"].ToString() is { Length: > 0 } role)
        {
            claims.Add(new Claim("role", role));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}
