using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// S1-103, then S1-60: a player's Goto ran on its connection's thread, its Update on the tick thread, and a tick
/// between Goto's writes lost the move (the E2E wait for the position timed out now and then). #129 locked them;
/// since S1-60 the connection queues the move in a <see cref="PlayerInbox"/> and only the tick moves the entity,
/// with no lock.
/// </summary>
public class MovementRaceTests
{
    private const int MOVES = 100_000;

    [Fact]
    public async Task MovesQueuedFromAnotherThread_AllArriveInOrderAsync()
    {
        var clock = new ServerClock(new FakeTimeProvider());
        var walker = new Walker();
        var inbox = new PlayerInbox();
        var ctx = new TickContext(clock, TimeSpan.FromMilliseconds(10), clock.Now);
        var last = 0;
        var lost = 0;
        var outOfOrder = 0;
        var pending = new System.Collections.Concurrent.ConcurrentQueue<PlayerInbox>(); // SimulationThread.Pending
        var stop = DateTime.UtcNow.AddSeconds(30);
        var tick = new Thread(() =>
        {
            // the tick: visits only a scheduled queue, then the entity; no animation data, so a move ends at once.
            // A schedule lost between the producer and the tick leaves moves queued forever: the deadline ends it
            while (Volatile.Read(ref last) < MOVES && lost == 0 && outOfOrder == 0 && DateTime.UtcNow < stop)
            {
                if (!pending.TryDequeue(out _))
                {
                    walker.Update(ctx);
                    continue;
                }

                inbox.Unschedule();
                while (inbox.TryDequeue(out var item))
                {
                    if (item.X != last + 1) outOfOrder = item.X;
                    walker.Goto(item.X, 0, clock.Now);
                    walker.Update(ctx);
                    if (walker.PositionX != item.X) lost = item.X;
                    Volatile.Write(ref last, item.X);
                }

                inbox.SignalEmptied();
                walker.Update(ctx);
            }
        }) { IsBackground = true };
        tick.Start();

        // the connection: queues, and now and then waits for the tick like a packet that is not queued
        for (var x = 1; x <= MOVES && tick.IsAlive; x++)
        {
            while (!inbox.TryEnqueue(new PlayerInbox.Item(null, x, 0)) && tick.IsAlive) Thread.SpinWait(10);
            if (inbox.TrySchedule()) pending.Enqueue(inbox);
            if (x % 1000 == 0) (await inbox.WaitUntilEmptyAsync()).Should().BeTrue("the tick runs the queue");
        }

        tick.Join(TimeSpan.FromSeconds(35)).Should().BeTrue();
        outOfOrder.Should().Be(0, "the tick runs a connection's moves in the order they came");
        lost.Should().Be(0, "every move reaches its target");
        last.Should().Be(MOVES);
    }

    [Fact]
    public async Task AWaitThatTimedOut_LeavesNoReleaseForTheNextAsync()
    {
        var inbox = new PlayerInbox();
        var item = new PlayerInbox.Item(null, 0, 0);
        inbox.TryEnqueue(item).Should().BeTrue();
        (await inbox.WaitUntilEmptyAsync()).Should().BeFalse("no tick runs it within the timeout");

        // the tick comes back late and empties it; then the next packet waits for it again
        while (inbox.TryDequeue(out _)) { }
        inbox.SignalEmptied();
        inbox.TryEnqueue(item).Should().BeTrue();
        var next = inbox.WaitUntilEmptyAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        next.IsCompleted.Should().BeFalse("a packet is still queued: the late release of the first wait is gone");

        while (inbox.TryDequeue(out _)) { }
        inbox.SignalEmptied();
        (await next.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Should().BeTrue();
        inbox.SignalEmptied(); // nothing waits: no release, so no SemaphoreFullException on the tick
    }

    [Fact]
    public async Task QueueingAndRunning_AllocateNothingAsync()
    {
        var inbox = new PlayerInbox();
        var move = new QuantumCore.API.Packets.CharacterMove(); // the reader's packet, made before the queue
        void Round()
        {
            for (var i = 0; i < PlayerInbox.Capacity; i++) inbox.TryEnqueue(new PlayerInbox.Item(move, i, 0));
            while (inbox.TryDequeue(out _)) { }
            inbox.SignalEmptied();
        }

        Round(); // JIT
        (await inbox.WaitUntilEmptyAsync()).Should().BeTrue();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            Round();
            _ = inbox.WaitUntilEmptyAsync(); // empty: a cached completed task
        }

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
    }

    [Fact]
    public void AFullQueue_RefusesMore()
    {
        var inbox = new PlayerInbox();
        for (var i = 0; i < PlayerInbox.Capacity; i++)
        {
            inbox.TryEnqueue(new PlayerInbox.Item(null, i, 0)).Should().BeTrue();
        }

        inbox.TryEnqueue(new PlayerInbox.Item(null, -1, 0)).Should().BeFalse("a client cannot fill the tick's memory");
        inbox.TryDequeue(out var first).Should().BeTrue();
        first.X.Should().Be(0);
        inbox.TryEnqueue(new PlayerInbox.Item(null, PlayerInbox.Capacity, 0)).Should().BeTrue("room again");
    }

    [Fact]
    public async Task WaitUntilEmpty_EndsWhenTheTickRanTheQueueAsync()
    {
        var inbox = new PlayerInbox();
        (await inbox.WaitUntilEmptyAsync()).Should().BeTrue("nothing queued");

        inbox.TryEnqueue(new PlayerInbox.Item(null, 1, 0)).Should().BeTrue();
        var wait = inbox.WaitUntilEmptyAsync();
        wait.IsCompleted.Should().BeFalse("a move is still queued");

        inbox.TryDequeue(out _).Should().BeTrue();
        inbox.SignalEmptied();
        (await wait).Should().BeTrue();
    }

    private sealed class Walker() : Entity(Substitute.For<IAnimationManager>(), 1)
    {
        public override EEntityType Type => EEntityType.MONSTER;
        public override byte HealthPercentage => 100;
        public override EBattleType GetBattleType() => EBattleType.MELEE;
        public override int GetMinDamage() => 0;
        public override int GetMaxDamage() => 0;
        public override int GetBonusDamage() => 0;
        public override uint GetPoint(EPoint point) => 0;
        public override void SetPoint(EPoint point, uint value) { }
        public override void AddPoint(EPoint point, int value) { }
        protected override void OnNewNearbyEntity(IEntity entity) { }
        protected override void OnRemoveNearbyEntity(IEntity entity) { }
        public override void OnDespawn() { }
        public override void ShowEntity(IConnection connection) { }
        public override void HideEntity(IConnection connection) { }
    }
}
