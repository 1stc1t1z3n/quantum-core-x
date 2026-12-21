using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets.Guild;
using QuantumCore.Game.Persistence;
using Xunit;

namespace E2E;

/// <summary>
/// A donation of experience to the guild: the player's experience is in the database before the guild takes it
/// (so a crash never leaves both), and the guild is charged only what fits up to its last level
/// </summary>
public sealed class GuildDonationTests
{
    /// <summary>Level 1 needs 300, level 2 needs 500, level 3 is the last</summary>
    private sealed class SmallTable : IGuildExperienceManager
    {
        public byte MaxLevel => 3;
        public uint GetNeededExperience(byte level) => level switch { 1 => 300u, 2 => 500u, _ => 0u };
        public ushort GetMaxPlayers(byte level) => (ushort)(30 + level);
        public Task LoadAsync(CancellationToken token = default) => Task.CompletedTask;
    }

    private static TestServer NewServer() => new()
    {
        ReplaceServices = services =>
        {
            services.RemoveAll<IGuildExperienceManager>();
            services.AddSingleton<IGuildExperienceManager, SmallTable>();
        }
    };

    private static async Task<(uint GuildId, Func<Task<(byte Level, uint Experience)>> Guild, Func<Task<uint>> Stored)>
        GuildOfAsync(TestServer server, string name, string guildName, byte level, uint guildExperience,
            uint experience, CancellationToken ct)
    {
        var player = server.Player(name);
        GuildData guild;
        using (var scope = server.Services.CreateScope())
        {
            guild = await scope.ServiceProvider.GetRequiredService<IGuildManager>()
                .CreateGuildAsync(guildName, player.Player.Id, ct);
            await scope.ServiceProvider.GetRequiredService<GameDbContext>().Guilds.Where(x => x.Id == guild.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(g => g.Level, level)
                    .SetProperty(g => g.Experience, guildExperience), ct);
        }

        await server.OnTheTickAsync(async () =>
        {
            await player.RefreshGuildAsync();
            player.SetPoint(EPoint.EXPERIENCE, experience);
        });

        async Task<(byte, uint)> GuildRowAsync()
        {
            using var scope = server.Services.CreateScope();
            var row = await scope.ServiceProvider.GetRequiredService<GameDbContext>().Guilds.AsNoTracking()
                .SingleAsync(x => x.Id == guild.Id, ct);
            return (row.Level, row.Experience);
        }

        async Task<uint> StoredAsync()
        {
            using var scope = server.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.AsNoTracking()
                .Where(x => x.Id == player.Player.Id).Select(x => x.Experience).SingleAsync(ct);
        }

        return (guild.Id, GuildRowAsync, StoredAsync);
    }

    [Fact]
    public async Task Donation_WhenTheGuildHasIt_TheExperienceOfThePlayerIsInTheDatabaseAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = NewServer();
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("doa", "Doador", ct);
        await using var _ = bot;
        var (_, guild, stored) = await GuildOfAsync(server, "Doador", "Doacoes", 1, 0, 250, ct);

        await bot.SendAsync(new GuildExperienceInvestPacket { Amount = 200 }, ct);

        await TestServer.WaitUntilAsync(async () => (await guild()).Experience == 200, "the guild took 200", ct);
        (await stored()).Should().Be(50, "the player's experience was committed before the guild took it");
        server.Player("Doador").Player.Experience.Should().Be(50);
    }

    [Fact]
    public async Task Donation_AboveWhatFitsInTheLastLevel_ChargesOnlyWhatFitsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = NewServer();
        await server.InitializeAsync();
        var (bot, _) = await server.EnterGameAsync("doa2", "Doador2", ct);
        await using var _ = bot;
        // level 2 needs 500, it has 400: 100 take it to the last level
        var (_, guild, stored) = await GuildOfAsync(server, "Doador2", "Cheia", 2, 400, 250, ct);

        await bot.SendAsync(new GuildExperienceInvestPacket { Amount = 200 }, ct);

        await TestServer.WaitUntilAsync(async () => (await guild()).Level == 3, "the guild is at the last level", ct);
        (await guild()).Should().Be(((byte)3, 0u));
        server.Player("Doador2").Player.Experience.Should().Be(150);
        (await stored()).Should().Be(150);
    }
}
