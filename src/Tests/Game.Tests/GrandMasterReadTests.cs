using AwesomeAssertions;
using NSubstitute;
using Core.Persistence;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets.Quest;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Quest;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;
using Xunit;

namespace Game.Tests;

#pragma warning disable xUnit1026 // the provider picks the database (TestDatabases.CurrentProvider), not the body

/// <summary>
/// S1-111: the soul stone's grand master read, as the original's quest training_grandmaster_skill and
/// LearnGrandMasterSkill (the rules), with the stone used up atomically (the world of these tests: the database of
/// each provider), and the alignment it costs (GrandMasterQuest.Alignment).
/// </summary>
public sealed partial class WriteBehindPropertyTests
{
    private const ESkill TRAINED = ESkill.THREE_WAY_CUT; // warrior, group A: the seeded player's

    /// <summary>
    /// Logged in with a stack of two soul stones and the skill at this level, and an alignment above any cost (no
    /// typed confirmation), unless given (internal units)
    /// </summary>
    private async Task<(PlayerEntity Player, ItemInstance Stone)> SoulStonesAsync(ESkillLevel level,
        uint readsBefore = 0, int alignment = 200000)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 11, 1);
        await world.Queue.FlushAsync();
        player.Skills.SetLevel(TRAINED, level);
        Trained(player).GrandMasterReads = readsBefore;
        player.Player.Alignment = alignment;
        return (player, player.Inventory.Items.Single(x => x.ItemId == SOUL_STONE));
    }

    private static Skill Trained(PlayerEntity player) => (Skill)player.Skills[TRAINED]!;

    /// <summary>
    /// Uses the stone and answers the dialog as the client does: the read waits for each answer (a choice: 0 is
    /// the first option), then the text typed, if the dialog asks for it. An answer the dialog no longer asks for is
    /// not sent.
    /// </summary>
    private static Task TrainAsync(PlayerEntity player, ItemInstance stone, params byte[] answers) =>
        TrainAsync(player, stone, null, answers);

    private static Task TrainAsync(PlayerEntity player, ItemInstance stone, string? typed, params byte[] answers)
    {
        var reading = new GrandMasterQuest(new QuestState(), player).UseSoulStoneAsync(stone);
        foreach (var answer in answers)
        {
            player.CurrentQuest?.Answer(answer);
        }

        if (typed is not null) (player.CurrentQuest as QuantumCore.Game.Quest.Quest)?.Input(typed);
        // a dialog left waiting (an answer it did not get) fails the test instead of hanging it
        return reading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    // the skill (first in the list), then "Train"
    private static readonly byte[] Train = [0, 0];

    /// <summary>The random draws of a read: the wait in hours (8 to 12), the roll over the book count, the skill's wait</summary>
    private static FixedRandom Rolls(int roll) =>
        new((min, max) => min == 1 ? roll : min); // the roll is the only draw from 1

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_OneStoneOfTwoUsedUp_TheReadsAndTheWaitSurviveTheRelog(DatabaseProvider provider)
    {
        var world = _world!;
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1);
        player.Random = Rolls(1); // a failed read
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await TrainAsync(player, stone, Train);

        stone.Count.Should().Be(1);
        Trained(player).Level.Should().Be(ESkillLevel.GRAND_MASTER_G1);
        Trained(player).GrandMasterReads.Should().Be(1);
        player.Player.GrandMasterNextReadTime.Should().BeInRange((int)before + 8 * 3600,
            (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 8 * 3600, "8 hours: the lowest draw");
        var wait = player.Player.GrandMasterNextReadTime;
        (await world.DatabaseStateAsync()).Should().Contain($"{SOUL_STONE}x1@", "the stone is written before the read");

        await LogoutAsync(player);
        var next = await world.LoginAsync();
        ((Skill)next.Skills[TRAINED]!).GrandMasterReads.Should().Be(1);
        next.Player.GrandMasterNextReadTime.Should().Be(wait);
        next.Alignment.Should().Be(200000 - 3330, "a failed G1 read costs number(1000 / 3, 1000 / 2): the lowest, 333");
        next.Skills[TRAINED]!.Level.Should().Be(ESkillLevel.GRAND_MASTER_G1);
        next.Dispose();
    }

    // The original's tables by grade (constants.cpp): a read succeeds when number(1, count) is 2, never while the
    // skill's reads are under the grade's minimum, always once they are over its maximum
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_SucceedsOnTwo_NeverUnderTheMinimum_AlwaysOverTheMaximum(DatabaseProvider provider)
    {
        (ESkillLevel Level, uint ReadsBefore, int Roll, bool Up)[] cases =
        [
            (ESkillLevel.GRAND_MASTER_G1, 0, 2, true), // read 1 of min 1
            (ESkillLevel.GRAND_MASTER_G1, 0, 1, false),
            (ESkillLevel.GRAND_MASTER_G1, 0, 3, false),
            (ESkillLevel.GRAND_MASTER_G4, 0, 2, false), // read 1, min 2: never
            (ESkillLevel.GRAND_MASTER_G4, 1, 2, true), // read 2 of min 2
            (ESkillLevel.GRAND_MASTER_G1, 5, 1, true), // read 6, max 5: always
            (ESkillLevel.GRAND_MASTER_G1, 4, 1, false), // read 5 of max 5: still the roll
            (ESkillLevel.GRAND_MASTER_G10, 35, 1, true), // read 36, max 35: always
        ];
        foreach (var (level, readsBefore, roll, up) in cases)
        {
            var (player, stone) = await SoulStonesAsync(level, readsBefore);
            player.Random = Rolls(roll);

            await TrainAsync(player, stone, Train);

            Trained(player).Level.Should().Be(up ? level + 1 : level, $"{level}, read {readsBefore + 1}, roll {roll}");
            Trained(player).GrandMasterReads.Should().Be(readsBefore + 1);
            stone.Count.Should().Be(1, "used up, success or not");
            player.Dispose();
        }
    }

    // number(1, count) over the grade's book count: count + 1 is the exclusive top of each roll seen
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_RollsOverTheGradesBookCount_HalvedByTheBookBonus(DatabaseProvider provider)
    {
        for (var grade = 0; grade < 10; grade++)
        {
            foreach (var bonus in new[] { false, true })
            {
                var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1 + (byte)grade, 1);
                if (bonus) GiveAffect(player, PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
                var tops = new List<long>();
                player.Random = new FixedRandom((min, max) =>
                {
                    if (min == 1) tops.Add(max);
                    return min;
                });

                await TrainAsync(player, stone, Train);

                var count = PlayerSkills.GrandMasterBookCount[grade];
                tops.Should().Equal([(bonus ? (count + 1) / 2 : count) + 1], $"G{grade + 1}, bonus {bonus}");
                player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeFalse("used up by the read");
                player.Dispose();
            }
        }
    }

    // AFFECT_SKILL_BOOK_BONUS goes in the same write as the stone: gone from the database too
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_TheBookBonus_IsUsedUpWithTheStone(DatabaseProvider provider)
    {
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G7, 5);
        GiveAffect(player, PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
        player.Random = Rolls(2);

        await TrainAsync(player, stone, Train);

        Trained(player).Level.Should().Be(ESkillLevel.GRAND_MASTER_G8);
        (await SavedAffectsAsync()).Should().NotContainKey(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
        (await _world!.DatabaseStateAsync()).Should().Contain($"{SOUL_STONE}x1@");
        player.Dispose();
    }

    // One wait for every skill: the second stone is refused before anything changes, unless the exorcism scroll's
    // affect is on, which the read then uses up (in the stone's write)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_TheWait_RefusesTheNextStone_UnlessTheExorcismScroll(DatabaseProvider provider)
    {
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1);
        player.Random = Rolls(1);
        await TrainAsync(player, stone, Train);
        var wait = player.Player.GrandMasterNextReadTime;

        await TrainAsync(player, stone, Train);

        stone.Count.Should().Be(1, "refused: still waiting");
        Trained(player).GrandMasterReads.Should().Be(1);
        player.Player.GrandMasterNextReadTime.Should().Be(wait);

        GiveAffect(player, PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);
        await TrainAsync(player, stone, Train);

        player.Inventory.Items.Should().NotContain(x => x.ItemId == SOUL_STONE);
        Trained(player).GrandMasterReads.Should().Be(2);
        player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().BeFalse();
        (await SavedAffectsAsync()).Should().NotContainKey(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);
        player.Dispose();
    }

    // The database refuses the stone (dead letter): the stone and the affects stay, nothing is read or waited
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_Refused_TheStoneAndTheBonusStay_NothingIsRead(DatabaseProvider provider)
    {
        var world = _world!;
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1);
        GiveAffect(player, PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
        await world.Queue.FlushAsync();
        player.Random = Rolls(2);
        await world.FailItemsAsync(true);

        await FluentActions.Awaiting(() => TrainAsync(player, stone, Train)).Should().ThrowAsync<DeadLetterException>();

        player.Connection.Received(1).Send(Arg.Is<QuestScript>(s => s.Source.EndsWith("[DONE]", StringComparison.Ordinal)));
        stone.Count.Should().Be(2);
        (Trained(player).Level, Trained(player).GrandMasterReads, player.Player.GrandMasterNextReadTime)
            .Should().Be((ESkillLevel.GRAND_MASTER_G1, 0u, 0));
        player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        player.Alignment.Should().Be(200000, "the success's cost is given back with the refused unit");
        await world.FailItemsAsync(false);
        (await world.DatabaseStateAsync()).Should().Contain($"{SOUL_STONE}x2@");
        player.Dispose();
    }

    // The original's alignment rules, at G1 (need 1000, in the quest's units: internal / 10): refused under
    // -19000 + need; negative doubles the cost; from 0 to need the player types the word first (no spaces, any
    // case), anything else ends the dialog; a success costs need, a failure number(need / 3, need / 2)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_Alignment_RefusesDoublesConfirmsAndCharges(DatabaseProvider provider)
    {
        (int Alignment, int Roll, string? Typed, bool Read, int After)[] cases =
        [
            (-180010, 2, null, false, -180010), // -18001 < -18000: refused
            (-180000, 1, null, true, -180000 - 6660), // negative: need 2000, a failure costs number(666, 1000)
            (-10, 2, null, true, -10 - 20000), // negative: a success costs the doubled need
            (20000, 2, null, true, 20000 - 10000), // 2000 >= need: no confirmation, a success costs 1000
            (10000, 1, null, true, 10000 - 3330), // exactly need: no confirmation
            (5000, 2, " Tr ain ", true, 5000 - 10000), // 500 < need: confirmed, and it goes negative
            (5000, 2, "nope", false, 5000),
            (0, 2, "", false, 0), // 0 asks too: an empty box ends it
        ];
        foreach (var (alignment, roll, typed, read, after) in cases)
        {
            var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1, alignment: alignment);
            player.Random = Rolls(roll);

            await TrainAsync(player, stone, typed, Train);

            var because = $"alignment {alignment}, typed {typed}";
            player.Alignment.Should().Be(after, because);
            stone.Count.Should().Be(read ? (byte)1 : (byte)2, because);
            Trained(player).GrandMasterReads.Should().Be(read ? 1u : 0u, because);
            player.CurrentQuest.Should().BeNull(because);
            player.Dispose();
        }
    }

    // The alignment changed while the dialog waited (kills, play time, /set): the cost is checked again with the
    // stone, so a cost that changed (here: now negative, doubled) ends the dialog with nothing used or charged
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_AlignmentChangedDuringTheDialog_NothingIsReadOrCharged(DatabaseProvider provider)
    {
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1, alignment: 20000);
        player.Random = Rolls(2);
        var reading = new GrandMasterQuest(new QuestState(), player).UseSoulStoneAsync(stone);
        player.CurrentQuest!.Answer(0); // the skill: costs 1000, no confirmation
        player.Player.Alignment = -10;

        player.CurrentQuest!.Answer(0); // "Train"
        await reading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        player.Alignment.Should().Be(-10);
        stone.Count.Should().Be(2);
        (Trained(player).Level, Trained(player).GrandMasterReads).Should().Be((ESkillLevel.GRAND_MASTER_G1, 0u));
        player.Dispose();
    }

    // G10's success is perfect master (40), which no stone trains any more
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_G10_GoesToPerfectMaster_ThenNothingToTrain(DatabaseProvider provider)
    {
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G10, 6);
        player.Random = Rolls(2);

        await TrainAsync(player, stone, Train);

        Trained(player).Level.Should().Be(ESkillLevel.PERFECT_MASTER_P);
        Trained(player).MasterType.Should().Be(ESkillMasterType.PERFECT_MASTER);
        ((PlayerSkills)player.Skills).GrandMasterSkills().Should().BeEmpty();
        player.Dispose();
    }

    // Nothing is used up when nothing is read: no skill group, no skill at G1-G10 (master, perfect master), or the
    // player cancels the choice or the confirmation
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_NothingToTrain_OrCancelled_UsesNothingUp(DatabaseProvider provider)
    {
        (ESkillLevel Level, bool Group, byte[] Answers)[] cases =
        [
            (ESkillLevel.GRAND_MASTER_G1, false, Train), // no skill group
            (ESkillLevel.MASTER_M10, true, Train),
            (ESkillLevel.PERFECT_MASTER_P, true, Train),
            (ESkillLevel.GRAND_MASTER_G1, true, [1]), // "Cancel" in the skill list
            (ESkillLevel.GRAND_MASTER_G1, true, [0, 1]), // "Cancel" at the confirmation
        ];
        foreach (var (level, group, answers) in cases)
        {
            var (player, stone) = await SoulStonesAsync(level);
            if (!group) player.Player.SkillGroup = 0;

            await TrainAsync(player, stone, answers);

            stone.Count.Should().Be(2, $"{level}, group {group}, answers {string.Join(",", answers)}");
            (Trained(player).Level, Trained(player).GrandMasterReads, player.Player.GrandMasterNextReadTime)
                .Should().Be((level, 0u, 0));
            player.CurrentQuest.Should().BeNull("the dialog ended");
            player.Dispose();
        }
    }

    // The stone left the bag while the dialog waited (here: dropped): the read is refused, nothing is used up
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GrandMaster_StoneGoneDuringTheDialog_NothingIsRead(DatabaseProvider provider)
    {
        var (player, stone) = await SoulStonesAsync(ESkillLevel.GRAND_MASTER_G1);
        var reading = new GrandMasterQuest(new QuestState(), player).UseSoulStoneAsync(stone);
        player.CurrentQuest!.Answer(0);
        player.RemoveItem(stone);

        player.CurrentQuest!.Answer(0);
        await reading;

        stone.Count.Should().Be(2);
        (Trained(player).GrandMasterReads, player.Player.GrandMasterNextReadTime).Should().Be((0u, 0));
        player.Dispose();
    }

    private static void GiveAffect(PlayerEntity player, uint type) =>
        player.AddAffect(type, QuantumCore.API.Game.Types.Items.EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
}
