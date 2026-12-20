using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>The affects survive a relog, as in the original (its affect table): saved, then put on again in the game</summary>
public sealed class AffectTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Relog_KeepsTheBookAffectAndTheBuffAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint buff = 94; // a skill's affect: its type is the skill
        var (bot, character) = await server.EnterGameAsync("afeto", "Afeto", ct);
        Guid accountId;
        await using (bot)
        {
            var player = (PlayerEntity)server.Player("Afeto");
            accountId = player.Player.AccountId;
            await server.OnTheTickAsync(() =>
            {
                player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0,
                    evenIfZero: true);
                player.AddAffect(buff, EApplyType.ATTACK_SPEED, 10, 0, 600, 0);
            });
            await bot.WaitForAsync<AffectAdd>(a => a.Type == buff, HeadlessClient.DefaultTimeout, ct);
        }

        // the lost connection saves the player (and its affects) once it is out of the world, and only then
        // (GameConnection.OnCloseAsync) deletes the session token; until then the auth answers ALREADY
        await TestServer.WaitUntilAsync(async () =>
        {
            using var scope = server.Services.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>()
                .GetAffectsAsync(character.Id);
            var session = await server.Services.GetRequiredService<ICacheManager>().Shared
                .ExistsAsync($"account:token:{accountId}");
            return server.World.GetPlayer("Afeto") is null && saved.Length == 2 && session == 0;
        }, "Afeto left, its affects were saved and its session ended", ct);

        var (again, _) = await server.EnterGameAsync("afeto", "Afeto", ct);
        await using var _ = again;

        var book = await again.WaitForAsync<AffectAdd>(a => a.Type == PlayerSkills.AFFECT_SKILL_BOOK_BONUS,
            HeadlessClient.DefaultTimeout, ct);
        book.Duration.Should().BeGreaterThan(536870000);
        var restored = await again.WaitForAsync<AffectAdd>(a => a.Type == buff, HeadlessClient.DefaultTimeout, ct);
        (restored.PointApplyOn, restored.ApplyValue).Should().Be(((byte)EApplyType.ATTACK_SPEED, 10));
        restored.Duration.Should().BeInRange(1, 600, "the time left at the logout");
        var relogged = (PlayerEntity)server.Player("Afeto");
        relogged.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        relogged.GetAffectBonus(EApplyType.ATTACK_SPEED).Should().Be(10);
    }

    [Fact]
    public async Task Death_TakesTheBuffOffAndKeepsTheBookAffectAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        const uint buff = 94;
        var (bot, character) = await server.EnterGameAsync("morte", "Morte", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Morte");
        await server.OnTheTickAsync(() =>
        {
            player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0,
                evenIfZero: true);
            player.AddAffect(buff, EApplyType.ATTACK_SPEED, 10, 0, 600, 0);
        });
        await bot.WaitForAsync<AffectAdd>(a => a.Type == buff, HeadlessClient.DefaultTimeout, ct);

        await server.OnTheTickAsync(player.Die);

        // as the original's ClearAffect at death: the client is told, the book affect (512) stays
        await bot.WaitForAsync<AffectRemove>(r => r.Type == buff, HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<CharacterDead>(d => d.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);
        player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        player.GetAffectBonus(EApplyType.ATTACK_SPEED).Should().Be(0);

        // and saved that way: a relog after dying does not bring the buff back
        await TestServer.WaitUntilAsync(async () =>
        {
            using var scope = server.Services.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>()
                .GetAffectsAsync(character.Id);
            return saved.Length == 1 && saved[0].Type == PlayerSkills.AFFECT_SKILL_BOOK_BONUS;
        }, "only the book affect is saved after the death", ct);
    }
}
