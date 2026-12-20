namespace QuantumCore.API;

/// <summary>
/// A character or guild name is taken, ignoring case ("Caixa" and "CAIXA" are one name). Thrown when two creates
/// race past the name check: the database's unique index lets one of them in and refuses the other, which gets
/// this instead of the database error. Nothing of the refused create was written.
/// </summary>
public sealed class NameInUseException : InvalidOperationException
{
    public NameInUseException()
    {
    }

    public NameInUseException(string message) : base(message)
    {
    }

    public NameInUseException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
