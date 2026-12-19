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
    /// Players that log in at the same moment must all get in. Today packets are handled on the connection
    /// threads, and two shared dictionaries are written there without a lock:
    /// <list type="bullet">
    /// <item><c>PacketManager._typeCache</c> (<c>TryGetPacketInfo</c>), filled on the first use of each packet
    /// type: "An item with the same key has already been added", then "Operations that change non-concurrent
    /// collections must have exclusive access" for every later packet, and the connections are closed;</item>
    /// <item>the static <c>GameEventManager</c>, where every player load registers the NPC events of
    /// <c>TestQuest.Init</c> (never removed, so each login also leaks its PlayerEntity).</item>
    /// </list>
    /// </summary>
    [Fact(Skip = "Known failure: concurrent logins corrupt PacketManager._typeCache and GameEventManager (S0-05 PR)")]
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
