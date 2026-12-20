using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.Caching.InMemory;

namespace Single.Tests;

public class InMemoryRedisStoreTests : RedisStoreContractTests
{
    protected override IRedisStore Store { get; } = new InMemoryRedisStore();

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
}
