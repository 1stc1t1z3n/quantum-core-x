namespace QuantumCore.Game.Persistence;

/// <summary>
/// The write-behind queue was already stopped (shutdown) when the change was enqueued: nothing was written. Safe to
/// undo in memory, like <see cref="DeadLetterException"/>. A queue that stops while the change waits for its commit
/// throws a plain <see cref="InvalidOperationException"/>: the row may be written.
/// </summary>
public sealed class WriteBehindStoppedException : InvalidOperationException
{
    public WriteBehindStoppedException()
    {
    }

    public WriteBehindStoppedException(string message) : base(message)
    {
    }

    public WriteBehindStoppedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
