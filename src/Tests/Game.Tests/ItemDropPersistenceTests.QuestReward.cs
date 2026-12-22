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
        [.. Enumerable.Range(0, items).Select(_ => new QuestRewardItem(VNUM))]);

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

    /// <summary>An error inside the step: its items are out of the bag and the player can get another reward</summary>
    [Fact]
    public async Task Complete_AnErrorInsideTheStep_LeavesNoItemsAndNothingPendingAsync()
    {
        var quest = NewRewardQuest();
        var broken = true;
        quest.State.Changed += _ =>
        {
            if (broken) throw new InvalidOperationException("simulated error in the step");
        };

        var complete = () => quest.CompleteStepAsync("open", "done", Reward(500));

        await complete.Should().ThrowAsync<InvalidOperationException>();
        _player.Inventory.Items.Should().BeEmpty();
        _player.RewardPending.Should().BeFalse();
        broken = false;
        quest.State.SetName("open");
        (await quest.CompleteStepAsync("open", "done", Reward(500))).Should().Be(QuestRewardResult.Granted);
        _player.Inventory.Items.Should().ContainSingle();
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

        await quest.Awaiting(x => x.CompleteStepAsync("open", "done", Reward(1_000))).Should().ThrowAsync<DeadLetterException>();
        await Queue.FlushAsync();
        _connection.DidNotReceive().Send(Arg.Any<SetItem>()); // the client saw nothing

        Queue.DeadLettered.Should().Be(1);
        (await DbGoldAsync()).Should().Be(gold);
        (await RowsAsync()).Should().BeEmpty();
        var saved = await SavedQuestsAsync();
        saved.Should().ContainSingle().Which.State.Should().Be("open");
    }

    /// <summary>The write is held: the item is held in memory, the client has seen nothing, and no other reward is given</summary>
    [Fact]
    public async Task Complete_WhileTheWriteIsHeld_TheItemIsHeldTheClientSawNothingAndAChainedStepWaitsAsync()
    {
        var quest = NewRewardQuest();
        // The row of the quest is written first and awaited, so the write that is held below is always the same one: the
        // UPDATE of the step. Held on the INSERT it raced with the consumer (a descheduled test thread let the first
        // write through before the hold, and the hold was never reached).
        await Queue.FlushAsync();
        var hold = HoldWrites("UPDATE", "PlayerQuests");

        var clock = System.Diagnostics.Stopwatch.StartNew();
        quest.State.AddFlag("kills", 1); // only queued: the tick does not wait
        var first = quest.CompleteStepAsync("open", "done", Reward(10));
        clock.Stop();
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
        await ReachedAsync(hold);

        first.IsCompleted.Should().BeFalse("it waits for the database");
        var item = _player.Inventory.Items.Should().ContainSingle().Subject;
        _player.IsHeld(item).Should().BeTrue();
        _connection.DidNotReceive().Send(Arg.Any<SetItem>());
        (await quest.CompleteStepAsync("done", "next", Reward(5))).Should().Be(QuestRewardResult.Busy);
        quest.State.Name.Should().Be("done");

        hold.Gate.Set();
        (await first).Should().Be(QuestRewardResult.Granted);
        _player.IsHeld(item).Should().BeFalse();
        _connection.Received(1).Send(Arg.Is<SetItem>(s => s.ItemId == VNUM));
        (await quest.CompleteStepAsync("done", "next", Reward(5))).Should().Be(QuestRewardResult.Granted);
        (await SavedQuestsAsync()).Should().ContainSingle().Which.State.Should().Be("next");
    }

    [Fact]
    public async Task Complete_TheCacheFails_TheRewardIsStillGivenAndShownAsync()
    {
        var quest = NewRewardQuest();
        _serverCache.FailSet = _ => true;
        _serverCache.FailDel = _ => true;

        var result = await quest.CompleteStepAsync("open", "done", Reward(10));

        _serverCache.FailSet = null;
        _serverCache.FailDel = null;
        result.Should().Be(QuestRewardResult.Granted);
        _connection.Received(1).Send(Arg.Is<SetItem>(s => s.ItemId == VNUM));
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Complete_DeadOrEndedSession_RefusesBeforeTouchingAnythingAsync()
    {
        var quest = NewRewardQuest();
        await Queue.FlushAsync();
        _player.Die();

        (await quest.CompleteStepAsync("open", "done", Reward(10))).Should().Be(QuestRewardResult.Unavailable);

        quest.State.Name.Should().Be("open");
        _player.Inventory.Items.Should().BeEmpty();
        Queue.Pending.Should().Be(0);
    }

    [Fact]
    public async Task Complete_SessionEnded_RefusesBeforeTouchingAnythingAsync()
    {
        var quest = NewRewardQuest();
        _player.AbortSession("test");

        (await quest.CompleteStepAsync("open", "done", Reward(10))).Should().Be(QuestRewardResult.Unavailable);

        quest.State.Name.Should().Be("open");
        _player.Inventory.Items.Should().BeEmpty();
    }

    /// <summary>The bag has room for the first two of three: none goes in, nothing is queued, the room is still there</summary>
    [Fact]
    public async Task Complete_TheLastOfSeveralItemsDoesNotFit_NothingChangesAsync()
    {
        var quest = NewRewardQuest();
        var bag = _player.Bag;
        await Queue.FlushAsync();
        for (var i = 0; i < bag.Size - 2; i++) bag.TryPlaceFirstFree(new ItemInstance { ItemId = VNUM, Count = 1 }).Should().BeTrue();
        var before = _player.Inventory.Items.Count;

        (await quest.CompleteStepAsync("open", "done", Reward(500, items: 3))).Should().Be(QuestRewardResult.NoSpace);

        quest.State.Name.Should().Be("open");
        _player.Inventory.Items.Count.Should().Be(before);
        Queue.Pending.Should().Be(0);
        _connection.DidNotReceive().Send(Arg.Any<SetItem>());
        bag.TryPlaceFirstFree(new ItemInstance { ItemId = VNUM, Count = 1 }).Should().BeTrue("the room is still free");
        bag.TryPlaceFirstFree(new ItemInstance { ItemId = VNUM, Count = 1 }).Should().BeTrue();
    }

    [Fact]
    public async Task Complete_TheSameRewardTwice_GivesTwoItemsOfItsOwnAsync()
    {
        var reward = Reward(0, items: 1);
        var quest = NewRewardQuest();

        (await quest.CompleteStepAsync("open", "done", reward)).Should().Be(QuestRewardResult.Granted);
        quest.State.SetName("open");
        (await quest.CompleteStepAsync("open", "done", reward)).Should().Be(QuestRewardResult.Granted);

        _player.Inventory.Items.Should().HaveCount(2);
        _player.Inventory.Items.Select(x => x.Id).Distinct().Should().HaveCount(2);
        (await RowsAsync()).Should().HaveCount(2);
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
