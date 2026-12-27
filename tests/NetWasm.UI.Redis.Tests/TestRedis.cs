using StackExchange.Redis;

namespace NetWasm.UI.Redis.Tests;

/// <summary>
/// A test against the Redis server in <c>NWUI_TEST_REDIS</c> (such as <c>localhost:6379</c>). Skipped without it, except
/// in CI, where it fails.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute()
    {
        if (TestRedis.Configuration is null && Environment.GetEnvironmentVariable("CI") is null)
        {
            Skip = "Set NWUI_TEST_REDIS to a Redis server, such as localhost:6379.";
        }
    }
}

// One test at a time: some cut every subscriber's connection.
[CollectionDefinition("redis", DisableParallelization = true)]
public sealed class RedisCollection : ICollectionFixture<TestRedis>;

public sealed class TestRedis : IAsyncLifetime
{
    private ConnectionMultiplexer? connection;

    public static string? Configuration => Environment.GetEnvironmentVariable("NWUI_TEST_REDIS") is { Length: > 0 } value ? value : null;

    public static string Required => Configuration ?? throw new InvalidOperationException("NWUI_TEST_REDIS is not set.");

    public ConnectionMultiplexer Connection => connection ?? throw new InvalidOperationException("NWUI_TEST_REDIS is not set.");

    public static string NewPrefix() => "nwui-test:" + Guid.NewGuid().ToString("N") + ":";

    public async Task InitializeAsync()
    {
        if (Configuration is { } configuration)
        {
            connection = await ConnectionMultiplexer.ConnectAsync(configuration + ",allowAdmin=true");
        }
    }

    public async Task DisposeAsync()
    {
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }
    }
}
