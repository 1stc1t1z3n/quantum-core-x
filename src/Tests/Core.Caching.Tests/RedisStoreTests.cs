using AwesomeAssertions;
using DotNet.Testcontainers.Builders;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.Caching;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Single.Tests;

/// <summary>The contract against a real Valkey, plus the wire format the BeetleX.Redis client used</summary>
public sealed class RedisStoreTests(ValkeyFixture valkey) : RedisStoreContractTests, IClassFixture<ValkeyFixture>
{
    protected override IRedisStore Store => valkey.Store;

    [Fact]
    public async Task WritesTheSameBytesAsTheBeetleXClientAsync()
    {
        // Measured with BeetleX.Redis 1.4.24 (JsonFormater): System.Text.Json defaults, lists with LPUSH. Same
        // bytes, so a server still on the old client reads what this one writes.
        var a = Guid.Parse("11111111-2222-3333-4444-555555555555");
        await Store.SetAsync("string", "abc");
        await Store.SetAsync("uint", 5u);
        await Store.SetAsync("object", new { A = 1, G = Guid.Empty });
        await Store.CreateList<Guid>("list").PushAsync(a, Guid.Empty);

        var raw = valkey.Raw;
        ((string?)await raw.StringGetAsync("string")).Should().Be("\"abc\"");
        ((string?)await raw.StringGetAsync("uint")).Should().Be("5");
        ((string?)await raw.StringGetAsync("object")).Should().Be("{\"A\":1,\"G\":\"00000000-0000-0000-0000-000000000000\"}");
        (await raw.ListRangeAsync("list")).Select(x => (string?)x).Should()
            .Equal("\"00000000-0000-0000-0000-000000000000\"", "\"11111111-2222-3333-4444-555555555555\"");
    }

    [Fact]
    public async Task AValueThatDoesNotDeserialize_DoesNotBreakTheNextCommandsAsync()
    {
        // With BeetleX.Redis this left the connection one reply behind: the next GET and INCR got the reply of the
        // command before. ItemExtensions.GetItemAsync relies on catching exactly this case.
        await valkey.Raw.StringSetAsync("corrupt", "not json");
        await Store.SetAsync("good", "value");

        var read = async () => await Store.GetAsync<string>("corrupt");
        await read.Should().ThrowAsync<Exception>();
        (await Store.GetAsync<string>("good")).Should().Be("value");
        (await Store.IncrAsync("counter")).Should().Be(1);
    }
}

/// <summary>One Valkey container, published only on 127.0.0.1 and removed at the end; no Ryuk container</summary>
public sealed class ValkeyFixture : IAsyncLifetime
{
    private RedisContainer _container = null!;
    private ConnectionMultiplexer _raw = null!;

    public RedisStore Store { get; private set; } = null!;

    /// <summary>The same database as <see cref="Store"/>, without its serialization</summary>
    public IDatabase Raw { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        _container = new RedisBuilder("valkey/valkey:9.1.1-alpine3.24")
            .WithCleanUp(false) // no Ryuk container (it listens on every interface)
            .WithAutoRemove(true) // Docker removes it when DisposeAsync stops it
            .WithCreateParameterModifier(parameters =>
            {
                foreach (var binding in parameters.HostConfig!.PortBindings!.Values.SelectMany(x => x))
                {
                    binding.HostIP = "127.0.0.1";
                }
            })
            .Build();
        await _container.StartAsync();

        var port = _container.GetMappedPublicPort(RedisBuilder.RedisPort);
        Store = new RedisStore(CacheStoreType.SERVER, NullLogger.Instance, new CacheOptions { Host = "127.0.0.1", Port = port });
        _raw = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{port}");
        Raw = _raw.GetDatabase((int)CacheStoreType.SERVER);
    }

    public async ValueTask DisposeAsync()
    {
        Store.Dispose();
        await _raw.DisposeAsync();
        await _container.DisposeAsync();
    }
}
