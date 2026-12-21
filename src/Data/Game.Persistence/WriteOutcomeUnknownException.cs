namespace QuantumCore.Game.Persistence;

/// <summary>
/// A change was refused after a commit attempt that failed on the connection: it is not known whether the first attempt
/// wrote it. Unlike <see cref="DeadLetterException"/> it is not safe to undo in memory (an item given back to the
/// ground may be a second copy), so callers that undo on a refusal let this one through and keep the item held.
/// The session is disconnected; the next login reads the database.
/// </summary>
public sealed class WriteOutcomeUnknownException : InvalidOperationException
{
    public WriteOutcomeUnknownException()
    {
    }

    public WriteOutcomeUnknownException(string message) : base(message)
    {
    }

    public WriteOutcomeUnknownException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
