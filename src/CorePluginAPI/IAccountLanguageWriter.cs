namespace QuantumCore.API;

/// <summary>
/// Keeps the language of an account (<c>/language</c>) where the account lives, the auth server: the next login reads
/// it from there. Throws if the service cannot be reached (the caller tells the player it was not kept).
/// </summary>
public interface IAccountLanguageWriter
{
    Task SaveAsync(Guid accountId, Language language, CancellationToken cancellationToken = default);
}
