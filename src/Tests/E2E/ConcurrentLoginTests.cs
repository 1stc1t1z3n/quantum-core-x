using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets.Skills;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class ConcurrentLoginTests(TestServer server) : IClassFixture<TestServer>
{
    private const int Bots = 8;

    /// <summary>
    /// Players that log in at the same moment must all get in. Regression for S1-22 (the packet type cache of
    /// <c>PacketManager</c>, filled from the connection threads, got corrupted and every later packet failed)
    /// and S1-23 (every player load wrote quest NPC events into the static, unlocked <c>GameEventManager</c>).
    /// Still fails (2 of 3 runs) on a third shared dictionary: <c>InMemoryRedisStore</c>, the cache of
    /// <c>Single</c>, is a plain <c>Dictionary</c> written from the connection threads. Concurrent
    /// <c>Empire</c>/<c>CreateCharacter</c> lose the temporary empire ("No empire has been selected before") or
    /// corrupt it ("Operations that change non-concurrent collections must have exclusive access" in
    /// <c>SetAsync</c>), and the connection is closed.
    /// </summary>
    [Fact(Skip = "Known failure: InMemoryRedisStore is not thread-safe (see the S1-04 PR)")]
    public async Task ManyBots_SelectCharacterAtTheSameTime_AllEnterTheWorldAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var names = Enumerable.Range(1, Bots).Select(i => $"Bot{i}").ToArray();
        var bots = await Task.WhenAll(names.Select(async name =>
        {
            await server.CreateAccountAsync(name.ToLowerInvariant());
            return await HeadlessClient.ConnectAsync(server.Auth, server.Game, name.ToLowerInvariant(),
                TestServer.Password, cancellationToken: ct);
        }));
        try
        {
            await Task.WhenAll(bots.Select(async (bot, i) =>
            {
                await bot.CreateOrSelectCharacterAsync(names[i], EPlayerClassGendered.NINJA_FEMALE, ct);
                await bot.EnterGameAsync(ct);
                await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);
            }));

            server.Services.GetRequiredService<IWorld>().GetPlayers().Select(p => p.Name)
                .Should().BeEquivalentTo(names);
        }
        finally
        {
            foreach (var bot in bots)
            {
                await bot.DisposeAsync();
            }
        }
    }
}
