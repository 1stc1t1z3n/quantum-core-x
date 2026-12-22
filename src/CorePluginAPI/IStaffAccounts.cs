namespace QuantumCore.API;

/// <summary>Tells whether an account belongs to staff (a character of it has command permissions). The login server uses it to keep such accounts out of the site's password changes</summary>
public interface IStaffAccounts
{
    Task<bool> IsStaffAsync(Guid accountId, CancellationToken token = default);
}
