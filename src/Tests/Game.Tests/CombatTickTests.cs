using System.Diagnostics.Metrics;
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
        watcher.Packets = [];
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
        watcher.Packets.Should().BeEmpty("nothing runs before the tick");

        world.Tick(0);

        // only the mover's packets (S1-131): the monster, hit, comes at the attacker and its own moves are not these
        watcher.Packets.Select(p => p switch
            {
                CharacterMoveOut m when m.Vid == mover.Vid => "move",
                AttackBroadcast a when a.AttackerVid == mover.Vid => "attack",
                _ => null,
            })
            .OfType<string>().Should().Equal("move", "attack");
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

    [Fact]
    public void AnAttackOnATargetThatDiedOrLeftInTheSameTick_DoesNothingAndThrowsNothing()
    {
        using var world = new TickWorld(mobs: 1, players: 3);
        var mob = world.AnyMonster;
        NextTo(mob, world.Players[0]); // within reach of all three (S2-04): they stand together
        var attack = new Attack { Vid = mob.Vid };
        foreach (var p in world.Players) p.Random = FixedRandom.Lowest;
        var before = world.LoggedErrors;

        // two hits in one tick, and the first one kills
        mob.Health = 1;
        world.Players[0].QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
        world.Players[1].QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
        world.Tick(0);
        mob.Dead.Should().BeTrue();
        var afterTheKill = mob.Health;

        // the dead monster leaves the map; a hit queued for it meanwhile finds nothing
        world.Players[2].QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
        for (var i = 0; i < 100 && world.Players[2].Map!.GetEntity(mob.Vid) is not null; i++) world.Tick(100);
        world.Players[2].Map!.GetEntity(mob.Vid).Should().BeNull("removed");
        world.Tick(0);

        mob.Health.Should().Be(afterTheKill, "a dead or gone target takes no more damage");
        (world.LoggedErrors - before).Should().Be(0, "nothing threw: {0}", string.Join(" | ", world.FirstErrors));
    }

    [Fact]
    public void TheTick_RecordsHowMuchWaitedForIt()
    {
        using var world = new TickWorld(mobs: 1, players: 7);
        var simulation = world.Get<SimulationThread>();
        var largest = new int[3]; // TickPlayersQueued, TickWorkPosted, TickPacketsQueued: the largest seen, by any world
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            var index = instrument.Name switch
            {
                "TickPlayersQueued" => 0, "TickWorkPosted" => 1, "TickPacketsQueued" => 2, _ => -1
            };
            if (instrument.Meter.Name == "QuantumCore:Game" && index >= 0) l.EnableMeasurementEvents(instrument, index);
        };
        // no allocation here: it also runs on the threads of the allocation tests
        listener.SetMeasurementEventCallback<int>((_, value, _, index) =>
        {
            ref var slot = ref largest[(int)index!];
            int seen;
            while (value > (seen = Volatile.Read(ref slot)) && Interlocked.CompareExchange(ref slot, value, seen) != seen)
            {
            }
        });
        listener.Start();

        var gone = new Attack { Vid = uint.MaxValue };
        foreach (var p in world.Players)
        {
            p.QueueForTheTick(new PlayerInbox.Item(gone, 0, 0)).Should().BeTrue();
            p.QueueForTheTick(new PlayerInbox.Item(gone, 0, 0)).Should().BeTrue();
        }

        for (var i = 0; i < 3; i++) simulation.Posted.Enqueue(() => { });
        world.Tick(0);

        largest[0].Should().BeGreaterThanOrEqualTo(7, "seven players had packets for the tick");
        largest[1].Should().BeGreaterThanOrEqualTo(3, "three pieces of work were posted");
        largest[2].Should().BeGreaterThanOrEqualTo(14, "each of the seven players had two packets");
    }
}
