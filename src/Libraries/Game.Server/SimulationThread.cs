namespace QuantumCore.Game;

/// <summary>
/// The game's tick thread (ADR-001). <see cref="GameServer"/> marks it while the tick runs; with no tick running
/// (unit tests, a server not started) nothing is queued and the handlers run where they are called, as before.
/// </summary>
internal sealed class SimulationThread
{
    private int _id;

    /// <summary>The tick is running: the work that belongs to it is queued for it</summary>
    public bool IsRunning => Volatile.Read(ref _id) != 0;

    /// <summary>The caller is the tick thread</summary>
    public bool IsCurrent => Volatile.Read(ref _id) == Environment.CurrentManagedThreadId;

    public void Enter() => Volatile.Write(ref _id, Environment.CurrentManagedThreadId);

    public void Exit() => Volatile.Write(ref _id, 0);
}
