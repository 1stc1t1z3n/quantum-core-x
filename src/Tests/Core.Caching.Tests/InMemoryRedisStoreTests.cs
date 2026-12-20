using AwesomeAssertions;
using QuantumCore.Caching.InMemory;

namespace Single.Tests;

public class InMemoryRedisStoreTests
{
    [Theory]
    [InlineData("accounts:*", "accounts:.*")]
    [InlineData("*:perms:*", ".*:perms:.*")]
    [InlineData("*:perms", ".*:perms")]
    [InlineData("accounts.*", @"accounts\..*")]
    public void RedisPatternToRegex(string redis, string regexString)
    {
        var regex = InMemoryRedisStore.RedisPatternToRegex(redis);
        regex.ToString().Should().BeEquivalentTo(regexString);
    }

    [Fact]
    public async Task DelAsync_ReturnsHowManyKeysWereDeleted_LikeRedisAsync()
    {
        // TokenLoginHandler consumes the session token with DelAsync: only the caller that gets 1 owns it
        var store = new InMemoryRedisStore();
        await store.SetAsync("token:1", "x");

        (await store.DelAsync("token:1")).Should().Be(1);
        (await store.DelAsync("token:1")).Should().Be(0);
        (await store.DelAsync("missing")).Should().Be(0);
    }

    // The Single host and the E2E tests use this store from every connection thread at once (S1-45)
    private const int Threads = 1000;

    [Fact]
    public async Task ConcurrentSetGetDel_OnTheSameKeys_DoNotCorruptTheStoreAsync()
    {
        var store = new InMemoryRedisStore();
        await Parallel.ForAsync(0, Threads, async (i, _) =>
        {
            var key = $"key:{i % 8}";
            await store.SetAsync(key, i);
            await store.GetAsync<object>(key);
            await store.ExistsAsync(key);
            await store.KeysAsync("key:*");
            await store.DelAsync(key);
        });

        await store.SetAsync("key:0", 42);
        (await store.GetAsync<int>("key:0")).Should().Be(42);
    }

    [Fact]
    public async Task ConcurrentDelAsync_OfTheSameKey_OnlyOneDeletesItAsync()
    {
        // Two TokenLogin with the same token at once: only one may consume it (S1-13)
        var store = new InMemoryRedisStore();
        for (var round = 0; round < 200; round++)
        {
            await store.SetAsync("token:1", "x");
            var results = new long[8];
            await Parallel.ForAsync(0, results.Length, async (i, _) => results[i] = await store.DelAsync("token:1"));
            results.Sum().Should().Be(1);
        }
    }

    [Fact]
    public async Task ConcurrentIncrAndPush_LoseNothingAsync()
    {
        var store = new InMemoryRedisStore();
        var list = store.CreateList<int>("list");
        await Parallel.ForAsync(0, Threads, async (i, _) =>
        {
            await store.IncrAsync("counter");
            await list.PushAsync(i);
        });

        (await store.GetAsync<int>("counter")).Should().Be(Threads);
        (await list.LenAsync()).Should().Be(Threads);
    }

    [Fact]
    public async Task ExpiredKey_IsGoneAsync()
    {
        var store = new InMemoryRedisStore();
        await store.SetAsync("k", "v");
        await store.SetAsync("kept", "v");
        (await store.ExpireAsync("k", TimeSpan.FromMilliseconds(1))).Should().Be(1);
        (await store.ExpireAsync("missing", TimeSpan.FromSeconds(1))).Should().Be(0);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        (await store.GetAsync<string>("k")).Should().BeNull();
        (await store.ExistsAsync("k")).Should().Be(0);
        (await store.KeysAsync("*")).Should().Equal("kept");
        (await store.DelAsync("k")).Should().Be(0);
    }
}
