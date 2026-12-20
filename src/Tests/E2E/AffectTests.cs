using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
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
        await using (bot)
        {
            var player = (PlayerEntity)server.Player("Afeto");
            player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0,
                evenIfZero: true);
            player.AddAffect(buff, EApplyType.ATTACK_SPEED, 10, 0, 600, 0);
            await bot.WaitForAsync<AffectAdd>(a => a.Type == buff, HeadlessClient.DefaultTimeout, ct);
        }

        // the lost connection saves the player (and its affects) once it is out of the world
        await TestServer.WaitUntilAsync(async () =>
        {
            using var scope = server.Services.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>()
                .GetAffectsAsync(character.Id);
            return server.World.GetPlayer("Afeto") is null && saved.Length == 2;
        }, "Afeto left and its affects were saved", ct);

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
}
