using AwesomeAssertions;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S1-60 step 2: combat runs on the tick. Before, every connection ran its Attack on its own thread, and two players
/// hitting one monster raced on its HP (<c>Health -= damage</c>) and on its damage map (a Dictionary).
/// </summary>
public class CombatTickTests
{
    private const int PLAYERS = 4;
    private const int HITS = 2000;

    [Fact]
    public void AttacksFromManyConnections_LoseNoDamage()
    {
        // the hits come with no game time between them: no pace check (S2-04)
        using var world = new TickWorld(mobs: 1, players: PLAYERS, unpacedAttacks: true);
        var mob = world.AnyMonster;
        mob.Health = 1_000_000_000;
        NextTo(mob, world.Players[0]); // within reach of every player (S2-04): they all stand at the same spot
        foreach (var p in world.Players) p.Health = int.MaxValue; // the monster hits back once: nobody dies of it
        var attack = new Attack { Vid = mob.Vid };
        var perHit = new long[PLAYERS];
        for (var i = 0; i < PLAYERS; i++)
        {
            world.Players[i].Random = FixedRandom.Lowest; // the same damage on every hit
            var before = mob.Health;
            world.Players[i].QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
            world.Tick(0);
            perHit[i] = before - mob.Health;
            perHit[i].Should().BePositive("the hit lands");
        }

        var start = mob.Health;
        var simulation = world.Get<SimulationThread>();
        var done = false;
        var tick = new Thread(() =>
        {
            simulation.Enter();
            try
            {
                // no game time passes: the monster neither hits back nor regenerates
                while (!Volatile.Read(ref done)) world.Tick(0);
            }
            finally
            {
                simulation.Exit();
            }
        }) { IsBackground = true };
        tick.Start();

        var connections = Enumerable.Range(0, PLAYERS).Select(i => new Thread(() =>
        {
            for (var hit = 0; hit < HITS; hit++)
            {
                while (!world.Players[i].QueueForTheTick(new PlayerInbox.Item(attack, 0, 0))) Thread.SpinWait(20);
            }
        })).ToList();
        connections.ForEach(c => c.Start());
        connections.ForEach(c => c.Join());

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((world.Players.Any(p => !p.Inbox.IsEmpty) || !simulation.Pending.IsEmpty) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(1);
        }

        Volatile.Write(ref done, true);
        tick.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();

        (start - mob.Health).Should().Be(perHit.Sum() * HITS, "every hit of every connection counts once");
    }

    [Fact]
    public void AMoveThenAnAttack_RunInTheClientsOrder()
    {
        using var world = new TickWorld(mobs: 1, players: 2);
        var mover = world.Players[0];
        NextTo(world.AnyMonster, mover);
        var watcher = world.Connections[1];
        watcher.Log = [];
        var move = new CharacterMove
        {
            MovementType = CharacterMovementType.MOVE, PositionX = mover.PositionX + 10, PositionY = mover.PositionY
        };

        TickPacketHandlers.RunsOnTheTick(move).Should().BeTrue();
        TickPacketHandlers.RunsOnTheTick(new Attack()).Should().BeTrue();
        TickPacketHandlers.RunsOnTheTick(new PlayerUseSkill()).Should().BeTrue();
        TickPacketHandlers.RunsOnTheTick(new TargetChange()).Should().BeTrue();

        mover.QueueForTheTick(new PlayerInbox.Item(move, 0, 0)).Should().BeTrue();
        mover.QueueForTheTick(new PlayerInbox.Item(new Attack { Vid = world.AnyMonster.Vid }, 0, 0)).Should()
            .BeTrue();
        watcher.Log.Should().BeEmpty("nothing runs before the tick");

        world.Tick(0);

        // then the monster, hit, comes at the attacker: its own move follows
        watcher.Log.Where(t => t == typeof(CharacterMoveOut) || t == typeof(AttackBroadcast)).Should()
            .StartWith([typeof(CharacterMoveOut), typeof(AttackBroadcast)]);
    }

    /// <summary>The monsters spawn up to 500 units from the players: put one where a player stands</summary>
    internal static void NextTo(IEntity mob, IEntity player)
    {
        var monster = (Entity)mob;
        monster.PositionX = player.PositionX;
        monster.PositionY = player.PositionY;
    }

    [Fact]
    public void QueueingAndDrainingAttacks_AllocateNothing()
    {
        using var world = new TickWorld(mobs: 1, players: 2);
        var player = world.Players[0];
        var handlers = world.Get<TickPacketHandlers>();
        // a target that is gone: the handler runs and returns, so what is left is the queue's own cost (a hit that
        // lands allocates its DamageInfo and AttackBroadcast, and the debug damage strings, as before the queue)
        var attack = new Attack { Vid = uint.MaxValue };

        var pending = world.Get<SimulationThread>().Pending;
        var listed = 0;

        long Round()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < PlayerInbox.Capacity; i++) player.QueueForTheTick(new PlayerInbox.Item(attack, 0, 0));
            while (pending.TryDequeue(out _)) listed++;
            player.DrainInbox(handlers);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Round(); // JIT
        var allocated = Round();
        allocated.Should().Be(0);
        listed.Should().Be(2, "a player is listed once per round, not once per packet");
        player.Inbox.IsEmpty.Should().BeTrue();
    }
}
