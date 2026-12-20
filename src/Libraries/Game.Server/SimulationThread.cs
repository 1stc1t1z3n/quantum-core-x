using System.Collections.Concurrent;
using QuantumCore.Game.World.Entities;
namespace QuantumCore.Game;

/// <summary>
/// The game's tick thread (ADR-001). <see cref="GameServer"/> marks it while the tick runs; with no tick running
/// (unit tests, a server not started) nothing is queued and the handlers run where they are called, as before.
/// </summary>
internal sealed class SimulationThread
{
    private int _id;

    /// <summary>
    /// The players with something in their <see cref="PlayerInbox"/>, once each (S1-60): the tick visits only these.
    /// A queue that stays small reuses its segment, so it does not allocate once warm.
    /// </summary>
    public ConcurrentQueue<PlayerEntity> Pending { get; } = new();

    /// <summary>
    /// Rare work from any thread for the tick: a GM command on another player or on monsters, a warp. Many
    /// producers, unlike a <see cref="PlayerInbox"/>.
    /// ponytail: a closure per call; fine for commands, not for packets (those go through the inbox)
    /// </summary>
    public ConcurrentQueue<Action> Posted { get; } = new();

    /// <summary>The tick is running: the work that belongs to it is queued for it</summary>
    public bool IsRunning => Volatile.Read(ref _id) != 0;

    /// <summary>The caller is the tick thread</summary>
    public bool IsCurrent => Volatile.Read(ref _id) == Environment.CurrentManagedThreadId;

    public void Enter() => Volatile.Write(ref _id, Environment.CurrentManagedThreadId);

    public void Exit() => Volatile.Write(ref _id, 0);
}
