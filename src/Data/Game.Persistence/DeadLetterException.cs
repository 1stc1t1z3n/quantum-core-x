namespace QuantumCore.Game.Persistence;

/// <summary>
/// The change was not written: the database refused it (write-behind dead letter, ADR-003) or it was discarded
/// because a change of the same player was refused before. Safe to undo in memory.
/// </summary>
public sealed class DeadLetterException : InvalidOperationException
{
    public DeadLetterException()
    {
    }

    public DeadLetterException(string message) : base(message)
    {
    }

    public DeadLetterException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
