using Testcontainers.Redis;
using Xunit;
using QuantumCore.Tests;

namespace Data.Auth.Tests.Fixtures;

public class RedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Container = new RedisBuilder("valkey/valkey:9.1.1-alpine3.24").OnLoopbackOnly().Build();
        await Container.StartWithLogAsync();
    }


    public async ValueTask DisposeAsync()
    {
        await Container.DisposeAsync();
    }
}