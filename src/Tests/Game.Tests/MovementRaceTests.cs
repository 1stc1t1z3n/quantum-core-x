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
/// S1-103: a player's Goto runs on its connection's thread (the move packet handler), its Update on the tick thread
/// (ADR-001 is not done yet). A tick between Goto's first write (MOVING) and its target used the old target and
/// set the entity IDLE: the move was lost, and the E2E wait for the position timed out now and then in the CI.
/// </summary>
public class MovementRaceTests
{
    [Fact]
    public void GotoDuringATick_IsNeverLost()
    {
        var clock = new ServerClock(new FakeTimeProvider());
        var walker = new Walker();
        var ctx = new TickContext(clock, TimeSpan.FromMilliseconds(10), clock.Now);
        var stop = false;
        var tick = new Thread(() =>
        {
            while (!Volatile.Read(ref stop)) walker.Update(ctx);
        }) { IsBackground = true };
        tick.Start();

        var lost = 0;
        try
        {
            // no animation data: every move ends on the next tick; the tick thread spins, so ticks land everywhere
            for (var x = 1; x <= 100_000 && lost == 0; x++)
            {
                walker.Goto(x, 0, clock.Now);
                var spins = 0;
                while (walker.PositionX != x && ++spins < 10_000_000) Thread.SpinWait(1);
                if (walker.PositionX != x) lost = x;
            }
        }
        finally
        {
            Volatile.Write(ref stop, true);
            tick.Join();
        }

        lost.Should().Be(0, "every Goto reaches its target");
    }

    // like a PlayerEntity: moved by its packet handlers too
    private sealed class Walker() : Entity(Substitute.For<IAnimationManager>(), 1, movedFromOtherThreads: true)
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
