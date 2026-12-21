using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore.API;
using Core.Persistence;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Quest;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;
using Xunit;

#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>QM-03: the reward of a quest step (state, items, yang) on the real player, all or nothing</summary>
public partial class ItemDropPersistenceTests
{
    private const string REWARD_ID = "reward_test";

    [Quest(REWARD_ID)]
    public sealed class RewardQuest(QuestState state, IPlayerEntity player) : QuantumCore.Game.Quest.Quest(state, player)
    {
        public override void Init()
        {
        }

        public Task<QuestRewardResult> CompleteStepAsync(string from, string to, QuestReward? reward) =>
            CompleteAsync(from, to, reward);
    }

    /// <summary>A reward quest wired as the quest manager wires it: every change of its state is queued for the player</summary>
    private RewardQuest NewRewardQuest(string state = "open")
    {
        var quest = new RewardQuest(new QuestState(REWARD_ID), _player);
        quest.State.Changed += changed => _player.SaveQuestState(changed.ToData());
        quest.State.SetName(state);
        return quest;
    }

    private static QuestReward Reward(uint gold, int items = 1) => new(gold, 0,
        [.. Enumerable.Range(0, items).Select(_ => new ItemInstance { ItemId = VNUM, Count = 1 })]);

    private async Task<QuestStateData[]> SavedQuestsAsync()
    {
        await Queue.FlushAsync();
        using var scope = _services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IQuestStateRepository>().GetAsync(PLAYER_ID);
    }

    [Fact]
    public async Task Complete_GivesStateItemAndGold_AndTheDatabaseHasAllOfItAsync()
    {
        var quest = NewRewardQuest();
        quest.State.SetFlag("kills", 10);
        var gold = _player.GetPoint(EPoint.GOLD);

        var result = await quest.CompleteStepAsync("open", "done", Reward(1_000));

        result.Should().Be(QuestRewardResult.Granted);
        quest.State.Name.Should().Be("done");
        _player.GetPoint(EPoint.GOLD).Should().Be(gold + 1_000);
        _player.Inventory.Items.Should().ContainSingle();
        var saved = (await SavedQuestsAsync()).Should().ContainSingle().Subject;
        (saved.QuestId, saved.State).Should().Be((REWARD_ID, "done"));
        saved.Flags.Should().BeEquivalentTo([new KeyValuePair<string, int>("kills", 10)]);
        (await RowsAsync()).Should().ContainSingle();
        (await DbGoldAsync()).Should().Be(gold + 1_000);
    }

    [Fact]
    public async Task Complete_TheSameDialogAnsweredTwice_GivesTheRewardOnceAsync()
    {
        var quest = NewRewardQuest();
        var gold = _player.GetPoint(EPoint.GOLD);

        // both start before either ends: the first claims the state before its first await
        var first = quest.CompleteStepAsync("open", "done", Reward(500));
        var second = quest.CompleteStepAsync("open", "done", Reward(500));

        (await Task.WhenAll(first, second)).Should().BeEquivalentTo([QuestRewardResult.Granted, QuestRewardResult.WrongState]);
        (await quest.CompleteStepAsync("open", "done", Reward(500))).Should().Be(QuestRewardResult.WrongState);
        _player.GetPoint(EPoint.GOLD).Should().Be(gold + 500);
        (await DbGoldAsync()).Should().Be(gold + 500);
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Complete_ItemsDoNotFit_NothingIsGivenAndTheStepIsBackAsync()
    {
        var quest = NewRewardQuest();
        var dbGold = await DbGoldAsync();
        var gold = _player.GetPoint(EPoint.GOLD);

        var result = await quest.CompleteStepAsync("open", "done", Reward(500, items: 181)); // the bag has 180 slots

        result.Should().Be(QuestRewardResult.NoSpace);
        quest.State.Name.Should().Be("open");
        _player.Inventory.Items.Should().BeEmpty();
        _player.GetPoint(EPoint.GOLD).Should().Be(gold);
        (await RowsAsync()).Should().BeEmpty();
        (await DbGoldAsync()).Should().Be(dbGold);
        (await SavedQuestsAsync()).Should().ContainSingle().Which.State.Should().Be("open");
        Queue.DeadLettered.Should().Be(0);
        (await quest.CompleteStepAsync("open", "done", Reward(500))).Should().Be(QuestRewardResult.Granted, "it can be tried again");
    }

    [Fact]
    public async Task Complete_TooMuchGold_RefusesBeforeChangingAnythingAsync()
    {
        var quest = NewRewardQuest();
        _player.SetPoint(EPoint.GOLD, 1_999_999_950);

        (await quest.CompleteStepAsync("open", "done", Reward(100))).Should().Be(QuestRewardResult.TooMuchGold);

        quest.State.Name.Should().Be("open");
        _player.Inventory.Items.Should().BeEmpty();
        _player.GetPoint(EPoint.GOLD).Should().Be(1_999_999_950);
    }

    [Fact]
    public async Task Complete_FromAStateTheQuestIsNotIn_ChangesNothingAsync()
    {
        var quest = NewRewardQuest("other");
        var gold = _player.GetPoint(EPoint.GOLD);

        (await quest.CompleteStepAsync("open", "done", Reward(500))).Should().Be(QuestRewardResult.WrongState);

        _player.GetPoint(EPoint.GOLD).Should().Be(gold);
        _player.Inventory.Items.Should().BeEmpty();
    }

    /// <summary>The database refuses the item: the step, the item and the yang are all missing after the dead letter</summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Complete_DatabaseRefuses_NeitherTheStepNorTheItemNorTheGoldIsWrittenAsync(DatabaseProvider provider)
    {
        var quest = NewRewardQuest();
        quest.State.SetFlag("kills", 10);
        await Queue.FlushAsync();
        var gold = await DbGoldAsync();
        await FailOnAsync(FAIL_INSERT);

        await quest.CompleteStepAsync("open", "done", Reward(1_000));
        await Queue.FlushAsync();

        Queue.DeadLettered.Should().Be(1);
        (await DbGoldAsync()).Should().Be(gold);
        (await RowsAsync()).Should().BeEmpty();
        var saved = await SavedQuestsAsync();
        saved.Should().ContainSingle().Which.State.Should().Be("open");
    }

    /// <summary>The save is only queued: a change of the state, and a whole reward, return while the database is still held</summary>
    [Fact]
    public async Task Save_IsOnlyQueued_TheTickNeverWaitsForTheDatabaseAsync()
    {
        var quest = NewRewardQuest();
        var hold = HoldWrites("INSERT", "PlayerQuests");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        quest.State.AddFlag("kills", 1); // the write is queued and the consumer stops at the held insert
        var result = await quest.CompleteStepAsync("open", "done", Reward(10));
        clock.Stop();

        result.Should().Be(QuestRewardResult.Granted);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "nothing in the tick waits for the write");
        await ReachedAsync(hold);
        (await _db.PlayerQuests.AsNoTracking().CountAsync(x => x.PlayerId == PLAYER_ID, TestContext.Current.CancellationToken)).Should().Be(0, "not committed yet");
        hold.Gate.Set();
        (await SavedQuestsAsync()).Should().ContainSingle().Which.State.Should().Be("done");
    }

    /// <summary>The player leaves with the step half done and comes back: the counter and the step are where they were</summary>
    [Fact]
    public async Task Relogin_QuestStateAndFlagsAreBackAsync()
    {
        _services.GetRequiredService<IQuestManager>().RegisterQuest(typeof(RewardQuest));
        await _player.LoadAsync();
        var quest = (RewardQuest)_player.Quests[typeof(RewardQuest).FullName!];
        quest.State.SetName("hunting");
        quest.State.AddFlag("kills", 5);
        await _player.OnDespawnAsync();

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.LoadAsync();

        var back = again.Quests[typeof(RewardQuest).FullName!].State;
        back.Name.Should().Be("hunting");
        back.GetFlag("kills").Should().Be(5);
        back.QuestId.Should().Be(REWARD_ID);
    }
}
