using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.Game.Skills;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Party;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>Heals and buffs on other players, dispel, and the slide of a blow that throws its victim</summary>
public sealed class SkillSupportTests(TestServer server) : IClassFixture<TestServer>, IAsyncLifetime
{
    private readonly List<MonsterEntity> _spawned = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() =>
        await server.OnTheTickAsync(() =>
        {
            foreach (var dog in _spawned) dog.Map?.DespawnEntity(dog);
        });

    private async Task<(HeadlessClient Bot, PlayerEntity Player)> ShamanAsync(string name, CancellationToken ct)
    {
        var (bot, _) = await server.EnterGameAsync(name.ToLowerInvariant(), name, ct, EPlayerClassGendered.SHAMAN_MALE);
        var player = (PlayerEntity)server.Player(name);
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_B);
            player.Skills.SetLevel(ESkill.CURE, ESkillLevel.NORMAL17);
            player.Skills.SetLevel(ESkill.SWIFTNESS, ESkillLevel.NORMAL17);
        });
        return (bot, player);
    }

    private static async Task PartyAsync(HeadlessClient leader, PlayerEntity lead, HeadlessClient guest,
        PlayerEntity member, CancellationToken ct)
    {
        await leader.SendAsync(new PartyInviteRequest { Vid = member.Vid }, ct);
        await guest.WaitForAsync<PartyInvite>(p => p.LeaderVid == lead.Vid, HeadlessClient.DefaultTimeout, ct);
        await guest.SendAsync(new PartyInviteAnswer { LeaderVid = lead.Vid, Accept = 1 }, ct);
        await leader.WaitForAsync<PartyLink>(p => p.Pid == member.Player.Id, HeadlessClient.DefaultTimeout, ct);
    }

    [Fact]
    public async Task Buff_AimedAtAPlayerOutsideTheParty_GoesToThemUnlessTheyAreOfAnotherKingdomOrFarAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (healer, healerPlayer) = await ShamanAsync("Benzedor", ct);
        await using var _ = healer;
        var (other, otherPlayer) = await ShamanAsync("Fiel", ct);
        await using var __ = other;

        await server.OnTheTickAsync(() => otherPlayer.Empire = healerPlayer.Empire == EEmpire.JINNO ? EEmpire.SHINSOO : EEmpire.JINNO);
        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)otherPlayer.Vid }, ct);
        await healer.SyncAsync(ct);
        otherPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse("another kingdom: refused");
        healerPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse("and not paid for");

        await server.OnTheTickAsync(() => otherPlayer.Empire = healerPlayer.Empire);
        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)otherPlayer.Vid }, ct);
        await healer.SyncAsync(ct);
        otherPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeTrue("same kingdom, in view and in reach, no party needed");
    }

    [Fact]
    public async Task Buff_AimedAtAPartyMember_GoesToThemAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (healer, healerPlayer) = await ShamanAsync("Curandeiro", ct);
        await using var _ = healer;
        var (friend, friendPlayer) = await ShamanAsync("Amigo", ct);
        await using var __ = friend;
        await PartyAsync(healer, healerPlayer, friend, friendPlayer, ct);

        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)friendPlayer.Vid }, ct);
        await healer.SyncAsync(ct);
        friendPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeTrue();
        healerPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse();
    }

    [Fact]
    public async Task Cure_OnAPartyMember_HealsAndTakesThePoisonOffAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (healer, healerPlayer) = await ShamanAsync("Cura", ct);
        await using var _ = healer;
        var (friend, friendPlayer) = await ShamanAsync("Ferido", ct);
        await using var __ = friend;
        await PartyAsync(healer, healerPlayer, friend, friendPlayer, ct);
        long before = 0;
        await server.OnTheTickAsync(() =>
        {
            friendPlayer.Health = 100;
            before = friendPlayer.Health;
            friendPlayer.StartDamageOverTime(EDamageType.POISON, healerPlayer, 1, 30, TimeSpan.FromSeconds(30));
        });
        friendPlayer.IsPoisoned.Should().BeTrue();

        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.CURE, TargetVid = (int)friendPlayer.Vid }, ct);
        await healer.SyncAsync(ct);

        friendPlayer.IsPoisoned.Should().BeFalse();
        friendPlayer.HasAffect(209).Should().BeFalse("the client's poison affect goes too");
        friendPlayer.Health.Should().BeGreaterThan(before, "50 HP back");
    }

    [Fact]
    public async Task Dispel_TakesTheBuffsOfAPlayerAndLeavesTheOthersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await ShamanAsync("Alvo", ct);
        await using var _ = bot;
        await server.OnTheTickAsync(() =>
        {
            player.AddAffect((uint)ESkill.SWIFTNESS, EApplyType.MOV_SPEED, 20, 0, 600, 0);
            player.AddAffect(200, EApplyType.MOV_SPEED, 20, 0, 600, 0); // a speed potion
            player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 600, 0, evenIfZero: true);
            player.RemoveGoodAffects();
        });
        player.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse();
        player.HasAffect(200).Should().BeFalse("the speed potion goes too");
        player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
    }

    [Fact]
    public async Task Crush_ThrowsTheVictimAwayAndStunsTheOneAimedAtAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("derrubador", "Derrubador", ct, EPlayerClassGendered.WARRIOR_MALE);
        await using var __ = bot;
        var player = (PlayerEntity)server.Player("Derrubador");
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_B);
            player.Skills.SetLevel(ESkill.BASH, ESkillLevel.NORMAL17);
        });
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        _spawned.Add(dog);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        var from = dog.PositionX;

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.BASH, TargetVid = (int)dog.Vid }, ct);
        await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.BASH }, ct);
        await bot.SyncAsync(ct);

        dog.PositionX.Should().BeGreaterThan(from + 100, "thrown away from the player, 200 units unless the ground stops it");
        dog.IsStunned.Should().BeTrue();
    }

    [Fact]
    public async Task Muyeong_OnStrikesOnItsOwn_OffStopsItAndItIsNotSavedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("muyeong", "Muyeong", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Muyeong");
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_B);
            player.Skills.SetLevel(ESkill.FLAME_SPIRIT, ESkillLevel.NORMAL17);
            player.Mana = 100;
        });
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 300, player.PositionY);
        _spawned.Add(dog);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.FLAME_SPIRIT, TargetVid = 0 }, ct);
        await bot.SyncAsync(ct);
        player.HasAffect((uint)ESkill.FLAME_SPIRIT).Should().BeTrue();
        dog.Health.Should().Be((int)dog.Proto.Hp, "nothing is hit before its first strike");

        // a packet of its hits is no way to hurt with it
        await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.FLAME_SPIRIT }, ct);
        await bot.SyncAsync(ct);
        dog.Health.Should().Be((int)dog.Proto.Hp);

        await TestServer.WaitUntilAsync(() => Task.FromResult(dog.Dead || dog.Health < (int)dog.Proto.Hp),
            "the Muyeong struck", ct);
        await server.OnTheTickAsync(() => player.AffectsToSave().Should().NotContain(a => a.Type == (uint)ESkill.FLAME_SPIRIT));

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.FLAME_SPIRIT, TargetVid = 0 }, ct);
        await bot.SyncAsync(ct);
        player.HasAffect((uint)ESkill.FLAME_SPIRIT).Should().BeFalse("used again, it goes off");
    }

    [Fact]
    public async Task Buff_OfAnotherPlayer_NeverReplacesOneThatIsAsGood_AndIsNotPaidAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (healer, healerPlayer) = await ShamanAsync("Fraco", ct);
        await using var _ = healer;
        var (other, otherPlayer) = await ShamanAsync("Forte", ct);
        await using var __ = other;
        long mana = 0;
        await server.OnTheTickAsync(() =>
        {
            otherPlayer.AddAffect((uint)ESkill.SWIFTNESS, EApplyType.MOV_SPEED, 50, 0, 600, 0); // better, and longer
            healerPlayer.Mana = healerPlayer.GetPoint(EPoint.MAX_SP);
            mana = healerPlayer.Mana;
        });

        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)otherPlayer.Vid }, ct);
        await healer.SyncAsync(ct);

        otherPlayer.HasAtLeast((uint)ESkill.SWIFTNESS, EApplyType.MOV_SPEED, 50, 600).Should().BeTrue("still the good one");
        healerPlayer.Mana.Should().Be(mana, "refused before it was paid");
    }

    [Fact]
    public async Task Buff_AimedAtADuelistFromOutside_OrAtSomeoneOutOfView_IsRefusedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (healer, healerPlayer) = await ShamanAsync("Intruso", ct);
        await using var _ = healer;
        var (red, redPlayer) = await ShamanAsync("Duelista1", ct);
        await using var __ = red;
        var (blue, bluePlayer) = await ShamanAsync("Duelista2", ct);
        await using var ___ = blue;
        await red.ChatAsync("/pvp Duelista2", ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await blue.ChatAsync("/pvp Duelista1", ct);
        await red.WaitForAsync<Pvp>(p => p.Mode == 2, HeadlessClient.DefaultTimeout, ct);

        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)redPlayer.Vid }, ct);
        await healer.SyncAsync(ct);
        redPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse("somebody in a duel gets nothing from outside");

        // out of the view of the user
        await server.OnTheTickAsync(() => bluePlayer.PositionX = healerPlayer.PositionX + 20000);
        await server.OnTheTickAsync(() => redPlayer.RemoveAffects((uint)ESkill.SWIFTNESS));
        var (far, farPlayer) = await ShamanAsync("Longe", ct);
        await using var ____ = far;
        await server.OnTheTickAsync(() => farPlayer.PositionX = healerPlayer.PositionX + 20000);
        await healer.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWIFTNESS, TargetVid = (int)farPlayer.Vid }, ct);
        await healer.SyncAsync(ct);
        farPlayer.HasAffect((uint)ESkill.SWIFTNESS).Should().BeFalse("too far to be seen");
    }
}
