namespace QuantumCore.Game.Persistence;

/// <summary>
/// The session of a character that writes through this scope (the one a <c>PlayerEntity</c> creates): the character's
/// id and the number character select raised in the database for this selection. The write-behind queue carries it on
/// every change and the database only takes the changes of the latest number (ADR-003). One per scope, bound once,
/// before the first write; unbound (id 0) in scopes that belong to no character, whose changes the queue attributes
/// to the owner's latest session in this core.
/// </summary>
public sealed class PlayerSession : IDisposable
{
    private readonly WriteBehindQueue _queue;

    public PlayerSession(WriteBehindQueue queue)
    {
        _queue = queue;
    }

    public uint PlayerId { get; private set; }

    public long Number { get; private set; }

    /// <summary>
    /// Bound to a character that has a row (id 0 is none: an entity that was never saved, as in tests, writes nothing
    /// the check could refuse)
    /// </summary>
    public bool IsBound => PlayerId != 0;

    /// <summary>Makes this scope the one of <paramref name="number"/>, the selection of the player that just raised it</summary>
    public void Bind(uint playerId, long number)
    {
        if (IsBound) throw new InvalidOperationException("The session is bound already");
        (Number, PlayerId) = (number, playerId);
        if (IsBound) _queue.Register(this);
    }

    public void Dispose()
    {
        if (IsBound) _queue.Unregister(this);
    }
}
