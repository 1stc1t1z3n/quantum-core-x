using System.Diagnostics;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.Caching;
using QuantumCore.Caching.Extensions;
using QuantumCore.Tests;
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

    [Fact]
    public async Task Keys_ScansInPages_WithoutKeysAsync()
    {
        // KEYS blocks Valkey for every core while it walks the keyspace; SCAN goes a page at a time
        for (var i = 0; i < ManyKeys; i++) await Store.SetAsync($"many:{i}", i);
        await valkey.Raw.ExecuteAsync("CONFIG", "RESETSTAT");

        (await Store.KeysAsync("many:*")).Should().HaveCount(ManyKeys);

        var stats = (string)(await valkey.Raw.ExecuteAsync("INFO", "commandstats"))!;
        stats.Should().NotContain("cmdstat_keys:");
        var scans = int.Parse(Regex.Match(stats, @"cmdstat_scan:calls=(\d+)").Groups[1].Value);
        scans.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task BothStores_ShareOneMultiplexerAsync()
    {
        // StackExchange.Redis: one multiplexer per process. Each one opens an interactive and a subscription
        // connection, so one per store meant 4 connections per server instead of 2.
        var before = await valkey.ClientCountAsync();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "Cache:Host", "127.0.0.1" }, { "Cache:Port", valkey.Port.ToString() },
            })
            .Build();
        var started = Stopwatch.StartNew();
        await using (var services = new ServiceCollection()
                         .AddSingleton<IConfiguration>(config)
                         .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                         .AddQuantumCoreCaching()
                         .BuildServiceProvider())
        {
            var cache = services.GetRequiredService<ICacheManager>();
            (await cache.Shared.PingAsync()).Should().BeTrue();
            (await cache.Server.PingAsync()).Should().BeTrue();
            cache.Server.Subscribe().Listen();
            TestContext.Current.TestOutputHelper!.WriteLine($"both stores up in {started.ElapsedMilliseconds} ms");

            (await valkey.ClientCountAsync() - before).Should().Be(2);
        }

        (await valkey.ClientCountAsync()).Should().Be(before, "the provider closes the multiplexer");
    }
}

/// <summary>One Valkey container (see <see cref="LoopbackContainers"/>)</summary>
public sealed class ValkeyFixture : IAsyncLifetime
{
    private RedisContainer _container = null!;
    private ConnectionMultiplexer _raw = null!;
    private ConnectionMultiplexer _store = null!;

    public RedisStore Store { get; private set; } = null!;

    /// <summary>The same database as <see cref="Store"/>, without its serialization</summary>
    public IDatabase Raw { get; private set; } = null!;

    public int Port { get; private set; }

    /// <summary>Connections Valkey has open (CLIENT LIST), this fixture's included</summary>
    public async Task<int> ClientCountAsync() =>
        ((string)(await Raw.ExecuteAsync("CLIENT", "LIST"))!).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

    public async ValueTask InitializeAsync()
    {
        _container = new RedisBuilder("valkey/valkey:9.1.1-alpine3.24")
            .OnLoopbackOnly()
            .Build();
        await _container.StartWithLogAsync();

        var port = Port = _container.GetMappedPublicPort(RedisBuilder.RedisPort);
        _store = RedisStore.Connect(new CacheOptions { Host = "127.0.0.1", Port = port });
        Store = new RedisStore(CacheStoreType.SERVER, NullLogger.Instance, _store);
        _raw = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{port},allowAdmin=true");
        Raw = _raw.GetDatabase((int)CacheStoreType.SERVER);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        await _raw.DisposeAsync();
        await _container.DisposeAsync();
    }
}
