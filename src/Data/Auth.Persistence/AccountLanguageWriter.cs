using Microsoft.EntityFrameworkCore;
using QuantumCore.API;

namespace QuantumCore.Auth.Persistence;

/// <summary>The auth server's own: one UPDATE of the account's row</summary>
public sealed class AccountLanguageWriter(AuthDbContext db) : IAccountLanguageWriter
{
    public async Task SaveAsync(Guid accountId, Language language, CancellationToken cancellationToken = default)
    {
        var code = Languages.Code(language);
        await db.Accounts.Where(x => x.Id == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Language, code), cancellationToken);
    }
}
