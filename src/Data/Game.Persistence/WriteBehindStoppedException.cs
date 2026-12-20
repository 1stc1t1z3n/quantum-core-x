namespace QuantumCore.Game.Persistence;

/// <summary>
/// The write-behind queue stopped (shutdown) before the change was committed: already stopped when it was enqueued,
/// or killed while it waited for its commit. Nothing of it was written, so it is safe to undo in memory, like
/// <see cref="DeadLetterException"/> (S1-102).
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
