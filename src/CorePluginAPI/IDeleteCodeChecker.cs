namespace QuantumCore.API;

/// <summary>
/// Asks the account service whether a delete code is the one of an account. The answer is a yes or a no: nothing of the
/// account leaves the service. An account that does not exist, a wrong code and too many attempts all answer no.
/// Throws if the service cannot be reached (the caller refuses then).
/// </summary>
public interface IDeleteCodeChecker
{
    Task<bool> MatchesAsync(Guid accountId, string code, CancellationToken cancellationToken = default);
}
