using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Items;

namespace Single.Tests;

/// <summary>
/// What the game expects from every <see cref="IRedisStore"/>: the in-memory one of Single and the E2E tests, and
/// the Redis/Valkey one. Each derived class runs all of these against its store.
/// </summary>
public abstract class RedisStoreContractTests : IAsyncLifetime
{
    protected abstract IRedisStore Store { get; }

    public async ValueTask InitializeAsync() => await Store.FlushAllAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task GetAsync_ReturnsWhatWasSet_OrDefaultWhenMissingAsync()
    {
        var item = new ItemInstance { Id = Guid.NewGuid(), PlayerId = 3, ItemId = 27001, Window = WindowType.INVENTORY, Position = 4, Count = 200 };
        await Store.SetAsync("item", item);
        await Store.SetAsync("empire", EEmpire.JINNO);
        await Store.SetAsync("address", "127.0.0.1:13001");

        (await Store.GetAsync<ItemInstance>("item")).Should().BeEquivalentTo(item);
        (await Store.GetAsync<EEmpire?>("empire")).Should().Be(EEmpire.JINNO);
        (await Store.GetAsync<string>("address")).Should().Be("127.0.0.1:13001");
        (await Store.GetAsync<string>("missing")).Should().BeNull();
        (await Store.GetAsync<uint>("missing")).Should().Be(0);
        (await Store.GetAsync<EEmpire?>("missing")).Should().BeNull();
    }

    /// <summary>
    /// The store keeps a copy, as Redis: an item changed after it was cached (in the inventory, not saved yet)
    /// does not change the cached one, which login may read.
    /// </summary>
    [Fact]
    public async Task SetAsync_KeepsACopy_LaterChangesToTheObjectAreNotCachedAsync()
    {
        var item = new ItemInstance { Id = Guid.NewGuid(), ItemId = 27001, Count = 1 };
        item.Sockets[0] = 1;
        item.Attributes[0] = new ItemAttribute(1, 50);
        await Store.SetAsync("item", item);

        item.Count = 2;
        item.Sockets[0] = 9;
        item.Attributes[0] = new ItemAttribute(7, 9);

        var cached = await Store.GetAsync<ItemInstance>("item");
        cached.Should().NotBeSameAs(item);
        cached.Count.Should().Be(1);
        cached.Sockets.Should().Equal(1, 0, 0);
        cached.Attributes[0].Should().Be(new ItemAttribute(1, 50));
    }

    [Fact]
    public async Task List_PushRangeRemoveAsync()
    {
        var list = Store.CreateList<Guid>("items:1:1");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await list.PushAsync(a, b);

        (await list.LenAsync()).Should().Be(2);
        (await list.RangeAsync(0, -1)).Should().BeEquivalentTo([a, b]);
        (await Store.ExistsAsync("items:1:1")).Should().Be(1);

        await list.RemAsync(1, a);
        (await list.RangeAsync(0, -1)).Should().Equal(b);
        (await list.IndexAsync(0)).Should().Be(b);
    }

    [Fact]
    public async Task PublishAsync_ReachesTheSubscriberAsync()
    {
        var channel = "account:drop-connection:" + Guid.NewGuid(); // the store may be shared by the tests
        var received = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscriber = Store.Subscribe();
        subscriber.Register<Guid>(channel, x => received.TrySetResult(x));
        subscriber.Listen();
        var id = Guid.NewGuid();

        (await Store.PublishAsync(channel, id)).Should().Be(1);
        (await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Should().Be(id);
    }

    [Fact]
    public async Task KeysAndDelAll_UseTheRedisPatternAsync()
    {
        await Store.SetAsync("players:a:0", 1);
        await Store.SetAsync("players:a:1", 1);
        await Store.SetAsync("player:1", 1);

        (await Store.KeysAsync("players:a:*")).Should().BeEquivalentTo("players:a:0", "players:a:1");
        await Store.DelAllAsync("players:*");
        (await Store.KeysAsync("*")).Should().Equal("player:1");
    }

    /// <summary>More keys than one SCAN page (250 in StackExchange.Redis): every page, each key once</summary>
    public const int ManyKeys = 1000;

    [Fact]
    public async Task Keys_WithMoreKeysThanOneScanPage_ReturnsEachMatchOnceAsync()
    {
        for (var i = 0; i < ManyKeys; i++) await Store.SetAsync($"many:{i}", i);
        await Store.SetAsync("other", 1);

        (await Store.KeysAsync("many:*")).Should()
            .BeEquivalentTo(Enumerable.Range(0, ManyKeys).Select(i => $"many:{i}"));
    }

    [Fact]
    public async Task DelAsync_ReturnsHowManyKeysWereDeleted_LikeRedisAsync()
    {
        // TokenLoginHandler consumes the session token with DelAsync: only the caller that gets 1 owns it
        await Store.SetAsync("token:1", "x");

        (await Store.DelAsync("token:1")).Should().Be(1);
        (await Store.DelAsync("token:1")).Should().Be(0);
        (await Store.DelAsync("missing")).Should().Be(0);
    }

    // The game uses the store from every connection thread at once (S1-45)
    private const int Threads = 1000;

    [Fact]
    public async Task ConcurrentSetGetDel_OnTheSameKeys_DoNotCorruptTheStoreAsync()
    {
        await Parallel.ForAsync(0, Threads, async (i, _) =>
        {
            var key = $"key:{i % 8}";
            await Store.SetAsync(key, i);
            await Store.GetAsync<object>(key);
            await Store.ExistsAsync(key);
            await Store.KeysAsync("key:*");
            await Store.DelAsync(key);
        });

        await Store.SetAsync("key:0", 42);
        (await Store.GetAsync<int>("key:0")).Should().Be(42);
    }

    [Fact]
    public async Task ConcurrentDelAsync_OfTheSameKey_OnlyOneDeletesItAsync()
    {
        // Two TokenLogin with the same token at once: only one may consume it (S1-13)
        for (var round = 0; round < 200; round++)
        {
            await Store.SetAsync("token:1", "x");
            var results = new long[8];
            await Parallel.ForAsync(0, results.Length, async (i, _) => results[i] = await Store.DelAsync("token:1"));
            results.Sum().Should().Be(1);
        }
    }

    [Fact]
    public async Task ConcurrentIncrAndPush_LoseNothingAsync()
    {
        var list = Store.CreateList<int>("list");
        await Parallel.ForAsync(0, Threads, async (i, _) =>
        {
            await Store.IncrAsync("counter");
            await list.PushAsync(i);
        });

        (await Store.GetAsync<int>("counter")).Should().Be(Threads);
        (await list.LenAsync()).Should().Be(Threads);
    }

    /// <summary>The login failures (S2-09): each one sets the lockout again, from the last failure</summary>
    [Fact]
    public async Task IncrWithAnExpiry_CountsAndSetsTheTtlEachTimeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        (await Store.IncrAsync("login:failed:1", TimeSpan.FromMilliseconds(1))).Should().Be(1);
        await Task.Delay(50, ct);
        (await Store.ExistsAsync("login:failed:1")).Should().Be(0, "expired");

        (await Store.IncrAsync("login:failed:1", TimeSpan.FromMinutes(1))).Should().Be(1);
        (await Store.IncrAsync("login:failed:1", TimeSpan.FromMinutes(1))).Should().Be(2);
        (await Store.GetAsync<int>("login:failed:1")).Should().Be(2);
        (await Store.IncrAsync("login:failed:1", TimeSpan.FromMilliseconds(1))).Should().Be(3);
        await Task.Delay(50, ct);
        (await Store.ExistsAsync("login:failed:1")).Should().Be(0, "each INCR sets the TTL again");
    }

    [Fact]
    public async Task IfEquals_ActsOnlyWhileTheKeyHoldsTheValueAsync()
    {
        // GameConnection ends a session only if the account key is still its own (a uint session key)
        await Store.SetAsync("account:token:1", 7u);

        (await Store.ExpireIfEqualsAsync("account:token:1", 8u, TimeSpan.FromMilliseconds(1))).Should().Be(0);
        (await Store.DelIfEqualsAsync("account:token:1", 8u)).Should().Be(0);
        (await Store.ExpireIfEqualsAsync("missing", 7u, TimeSpan.FromSeconds(1))).Should().Be(0);
        (await Store.DelIfEqualsAsync("missing", 7u)).Should().Be(0);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        (await Store.GetAsync<uint>("account:token:1")).Should().Be(7u, "a different value leaves the key alone");

        (await Store.ExpireIfEqualsAsync("account:token:1", 7u, TimeSpan.FromMilliseconds(1))).Should().Be(1);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        (await Store.ExistsAsync("account:token:1")).Should().Be(0, "the same value set the TTL");

        await Store.SetAsync("account:token:1", 7u);
        (await Store.DelIfEqualsAsync("account:token:1", 7u)).Should().Be(1);
        (await Store.ExistsAsync("account:token:1")).Should().Be(0);
    }

    [Fact]
    public async Task DelIfEqualsWithADependentKey_FreesTheSessionOnlyWhileTheOwnerIsTheSameAsync()
    {
        // SessionManager frees a session at start only while account:core is still this core's
        await Store.SetAsync("account:core:1", "a/7");
        await Store.SetAsync("account:token:1", 7u);

        (await Store.DelIfEqualsAsync("account:core:1", "b/7", "account:token:1", 7u)).Should().Be(0);
        (await Store.ExistsAsync("account:core:1")).Should().Be(1, "another owner leaves both alone");
        (await Store.ExistsAsync("account:token:1")).Should().Be(1);

        await Store.SetAsync("account:token:1", 8u); // a newer session
        (await Store.DelIfEqualsAsync("account:core:1", "a/7", "account:token:1", 7u)).Should().Be(1);
        (await Store.ExistsAsync("account:core:1")).Should().Be(0);
        (await Store.GetAsync<uint>("account:token:1")).Should().Be(8u, "a different session key is left alone");

        await Store.SetAsync("account:core:1", "a/8");
        (await Store.DelIfEqualsAsync("account:core:1", "a/8", "account:token:1", 8u)).Should().Be(2);
        (await Store.ExistsAsync("account:core:1")).Should().Be(0);
        (await Store.ExistsAsync("account:token:1")).Should().Be(0);
        (await Store.DelIfEqualsAsync("missing", "a/8", "account:token:1", 8u)).Should().Be(0);
    }

    [Fact]
    public async Task SetAsyncWithExpiry_SetsTheValueAndItsTtlAsync()
    {
        await Store.SetAsync("token:1", 5u, TimeSpan.FromMilliseconds(50));
        await Store.SetAsync("kept", 6u, TimeSpan.FromMinutes(1));

        (await Store.GetAsync<uint>("token:1")).Should().Be(5u);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        (await Store.ExistsAsync("token:1")).Should().Be(0);
        (await Store.GetAsync<uint>("kept")).Should().Be(6u);
    }

    [Fact]
    public async Task ExpiredKey_IsGoneAsync()
    {
        await Store.SetAsync("k", "v");
        await Store.SetAsync("kept", "v");
        (await Store.ExpireAsync("k", TimeSpan.FromMilliseconds(1))).Should().Be(1);
        (await Store.ExpireAsync("missing", TimeSpan.FromSeconds(1))).Should().Be(0);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        (await Store.GetAsync<string>("k")).Should().BeNull();
        (await Store.ExistsAsync("k")).Should().Be(0);
        (await Store.KeysAsync("*")).Should().Equal("kept");
        (await Store.DelAsync("k")).Should().Be(0);
    }
}
