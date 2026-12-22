using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.Game.Persistence;

namespace QuantumCore.Game.Services;

public sealed class GameStaffAccounts(GameDbContext db) : IStaffAccounts
{
    public async Task<bool?> IsStaffAsync(Guid accountId, CancellationToken token = default) =>
        await db.PermissionUsers.AsNoTracking().AnyAsync(x => x.Player.AccountId == accountId, token);
}
