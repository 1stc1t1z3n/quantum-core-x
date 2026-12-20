using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Quest;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Quest;

namespace Game.Tests;

/// <summary>
/// Quest NPC events belong to the player's quest instance: loading a player must not write the process-wide
/// <see cref="GameEventManager"/> (loads run concurrently on the connection threads) nor keep the player alive.
/// </summary>
public class QuestEventTests
{
    private const uint ClickNpc = 20354; // TestQuest
    private const uint GiveNpc = 20016; // TestQuest

    private static QuestManager Quests()
    {
        var services = new ServiceCollection().AddSingleton(Substitute.For<IItemManager>()).BuildServiceProvider();
        var quests = new QuestManager(services, NullLogger<QuestManager>.Instance);
        quests.RegisterQuest(typeof(TestQuest));
        return quests;
    }

    private static IPlayerEntity Player(uint vid)
    {
        var player = Substitute.For<IPlayerEntity>();
        player.Vid.Returns(vid);
        player.Quests.Returns(new Dictionary<string, IQuest>());
        return player;
    }

    private static int SharedEvents() => GameEventManager.CountNpcEvents(ClickNpc) + GameEventManager.CountNpcEvents(GiveNpc);

    [Fact]
    public void ConcurrentLoads_DoNotThrowNorWriteSharedEvents()
    {
        var quests = Quests();
        var before = SharedEvents();
        var players = Enumerable.Range(1, 500).Select(i => Player((uint)i)).ToArray();

        Parallel.ForEach(players, quests.InitializePlayer);

        players.Should().AllSatisfy(p => p.Quests.Should().ContainKey(typeof(TestQuest).FullName!));
        SharedEvents().Should().Be(before);
    }

    [Fact]
    public void LoginsAndLogouts_LeaveNoHandlerAndNoReferenceToThePlayer()
    {
        var quests = Quests();
        var before = SharedEvents();

        var first = LoginAndLogout(quests);
        for (var i = 0; i < 100; i++)
        {
            LoginAndLogout(quests);
        }

        SharedEvents().Should().Be(before);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        first.IsAlive.Should().BeFalse("nothing may keep a logged out player alive");
    }

    // Not an NSubstitute substitute: NSubstitute keeps the substitutes it last saw in its per-thread call state,
    // so whether one is still reachable depends on threads and JIT (always alive in Release), not on our code.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoginAndLogout(QuestManager quests)
    {
        var player = DispatchProxy.Create<IPlayerEntity, FakePlayer>();
        quests.InitializePlayer(player);
        Assert.True(player.Quests.ContainsKey(typeof(TestQuest).FullName!)); // not AwesomeAssertions: no extra holder
        return new WeakReference(player);
    }

    /// <summary>Player with only <see cref="IPlayerEntity.Quests"/>; every other member returns its default.</summary>
    public class FakePlayer : DispatchProxy
    {
        private readonly Dictionary<string, IQuest> _quests = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_Quests" ? _quests
            : targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
    }

    [Fact]
    public void NpcClick_RunsOnlyTheClickingPlayersQuest()
    {
        var quests = Quests();
        var a = Player(1);
        var b = Player(2);
        quests.InitializePlayer(a);
        quests.InitializePlayer(b);

        // TestQuest then waits for the player's answer, so the task stays pending
        _ = GameEventManager.OnNpcClickAsync(ClickNpc, a, 99);

        a.Connection.Received().Send(Arg.Any<QuestScript>());
        b.Connection.DidNotReceive().Send(Arg.Any<QuestScript>());
        a.CurrentQuest.Should().BeSameAs(a.Quests[typeof(TestQuest).FullName!]);
    }

    [Fact]
    public void Answer_OptionNotOffered_IsIgnored()
    {
        var quests = Quests();
        var player = Player(1);
        quests.InitializePlayer(player);
        var dialog = GameEventManager.OnNpcClickAsync(ClickNpc, player, 99); // a [NEXT] page, then 2 options
        player.CurrentQuest!.Answer(0).Should().BeFalse("no choice is waiting yet, only the [NEXT] page");
        player.CurrentQuest.Answer(254).Should().BeTrue();

        player.CurrentQuest.Answer(2).Should().BeFalse("only options 0 and 1 were offered");
        player.CurrentQuest.Answer(250).Should().BeFalse();
        dialog.IsCompleted.Should().BeFalse();

        player.CurrentQuest.Answer(1).Should().BeTrue();
        dialog.IsCompletedSuccessfully.Should().BeTrue();
        // a second answer (double click, or forged) must not throw on the completed choice
        player.CurrentQuest.Answer(0).Should().BeFalse();
    }

    [Theory]
    [InlineData(251)]
    [InlineData(254)]
    [InlineData(255)]
    public void Answer_Above250_IsContinueLikeTheOriginal(byte answer)
    {
        var quests = Quests();
        var player = Player(1);
        quests.InitializePlayer(player);
        var dialog = GameEventManager.OnNpcClickAsync(ClickNpc, player, 99); // a [NEXT] page, then a choice

        // the original's ScriptAnswer: every answer above 250 is "continue", never an option
        player.CurrentQuest!.Answer(answer).Should().BeTrue();
        dialog.IsCompleted.Should().BeFalse("the choice still waits for an option");
    }

    [Fact]
    public async Task NpcMenu_AnswerOutOfRange_IsIgnoredInsteadOfThrowingAsync()
    {
        // Two events on one NPC: GameEventManager asks which one with InternalQuest, then runs events[selected]
        var npc = 4_100_000_000u;
        var ran = new List<string>();
        GameEventManager.RegisterNpcClickEvent("a", npc, (_, _) => { ran.Add("a"); return Task.CompletedTask; });
        GameEventManager.RegisterNpcClickEvent("b", npc, (_, _) => { ran.Add("b"); return Task.CompletedTask; });
        var player = Player(1);
        var menu = new InternalQuest(new QuantumCore.API.Core.Models.QuestState(), player);
        player.GetQuestInstance<InternalQuest>().Returns(menu);

        var click = GameEventManager.OnNpcClickAsync(npc, player, 99);
        menu.Answer(7).Should().BeFalse();
        click.IsFaulted.Should().BeFalse("events[7] does not exist");

        menu.Answer(1).Should().BeTrue();
        await click;
        ran.Should().Equal("b");
    }

    [Fact]
    public void ClickNpcHandler_ReturnsWhileTheDialogWaitsForTheAnswer()
    {
        var quests = Quests();
        var player = Player(1);
        quests.InitializePlayer(player);
        var npc = Substitute.For<IEntity>();
        npc.Vid.Returns(99u);
        npc.EntityClass.Returns(ClickNpc);
        player.Map!.GetEntity(99).Returns(npc);
        var connection = Substitute.For<IGameConnection>();
        connection.Player.Returns(player);

        var handled = new ClickNpcHandler(NullLogger<ClickNpcHandler>.Instance)
            .ExecuteAsync(new GamePacketContext<ClickNpc>(new ClickNpc { Vid = 99 }, connection),
                TestContext.Current.CancellationToken);

        // the connection reads its packets one after the other: the answer only arrives after this returns
        handled.IsCompleted.Should().BeTrue();
        player.CurrentQuest!.Answer(254).Should().BeTrue();
    }
}
