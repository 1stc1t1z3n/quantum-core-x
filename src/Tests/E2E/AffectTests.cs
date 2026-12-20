using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World;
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

    /// <summary>
    /// As the original's ComputeAffect: the speed potion makes the player run faster, the player near it sees the
    /// new speed (CharacterUpdate), and the movement check takes the longer steps it allows. Without the potion the
    /// same steps are too fast.
    /// </summary>
    [Fact]
    public async Task SpeedPotion_TheNeighbourSeesItAndTheFasterStepsAreAcceptedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("pocao", "Pocao", ct);
        await using var _ = bot;
        var (viewer, _) = await server.EnterGameAsync("vizinho", "Vizinho", ct);
        await using var __ = viewer;
        var player = (PlayerEntity)server.Player("Pocao");
        var neighbour = (PlayerEntity)server.Player("Vizinho");
        await viewer.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);
        var before = player.MovementSpeed;

        await server.GiveItemAsync(player, TestServer.SpeedPotion);
        var potion = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.SpeedPotion,
            HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);
        var seen = await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.MoveSpeed > before,
            HeadlessClient.DefaultTimeout, ct);
        seen.MoveSpeed.Should().Be(player.MovementSpeed);
        player.Inventory.Items.Should().NotContain(i => i.ItemId == TestServer.SpeedPotion, "it is used up");

        // two steps back to back, more than the movement budget at the old speed holds (BurstMs of running plus the
        // slack) and less than at the new one; no step was sent since the spawn, so the budget is full
        var steps = (Entity.RunSpeedPerMs(PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED, before) * MovementValidator.BurstMs +
                     MovementValidator.Slack) * 0.6;
        (Entity.RunSpeedPerMs(PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED, player.MovementSpeed) *
         MovementValidator.BurstMs).Should().BeGreaterThan(2 * steps, "the new speed holds both steps");
        var (startX, startY) = (player.PositionX, player.PositionY);
        await RunAsync(bot, startX, startY, (int)steps, "pocao", ct);
        player.PositionX.Should().Be(startX + 2 * (int)steps);
        server.Logs.Should().NotContain(l => l.Contains("Movement of Pocao") && l.Contains("refused"));

        // the potion raises the budget, it does not lift it: two more steps right away are too fast
        await RunAsync(bot, startX + 2 * (int)steps, startY, (int)steps, "pocao2", ct);
        server.Logs.Should().Contain(l => l.Contains("Movement of Pocao") && l.Contains("refused (TooFast"));
        player.PositionX.Should().BeLessThan(startX + 4 * (int)steps);

        // the same two steps by the neighbour, with no potion: the second one is refused
        var (x, y) = (neighbour.PositionX, neighbour.PositionY);
        await RunAsync(viewer, x, y, (int)steps, "vizinho", ct);
        server.Logs.Should().Contain(l => l.Contains("Movement of Vizinho") && l.Contains("refused (TooFast"));
        neighbour.PositionX.Should().BeLessThan(x + 2 * (int)steps);
    }

    private static async Task RunAsync(HeadlessClient bot, int x, int y, int step, string name, CancellationToken ct)
    {
        await bot.SendAsync(Step(CharacterMovementType.MOVE, x + step, y), ct);
        await bot.SendAsync(Step(CharacterMovementType.WAIT, x + 2 * step, y), ct);
        // unknown command: answered on the same connection after the steps
        await bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/barreira" + name },
            ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("barreira" + name), HeadlessClient.DefaultTimeout,
            ct);
    }

    private static CharacterMove Step(CharacterMovementType type, int x, int y) => new()
    {
        MovementType = type, PositionX = x, PositionY = y, Time = (uint)Environment.TickCount
    };
}
