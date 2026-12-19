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
}
