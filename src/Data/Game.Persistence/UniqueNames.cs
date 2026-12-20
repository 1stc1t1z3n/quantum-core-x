using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace QuantumCore.Game.Persistence;

/// <summary>
/// Character and guild names are unique ignoring case, in the database: the indexes of the migration
/// <c>UniqueNamesIgnoreCase</c> (<c>lower(Name)</c> on SQLite and PostgreSQL; on MySQL a plain unique index, as its
/// collations compare ignoring case). The name checks before a create only give the friendly answer early; when two
/// creates race, the index decides.
/// </summary>
public static class UniqueNames
{
    public const string PLAYER_INDEX = "IX_Players_Name_IgnoreCase";
    public const string GUILD_INDEX = "IX_Guilds_Name_IgnoreCase";
    public const int PLAYER_NAME_LENGTH = 24;
    public const int GUILD_NAME_LENGTH = 12;
    private const string MIGRATION = "_UniqueNamesIgnoreCase";

    /// <summary>
    /// The insert broke <paramref name="index"/>. The three providers name the index in the message (PostgreSQL
    /// "violates unique constraint", MySQL "Duplicate entry ... for key", SQLite "UNIQUE constraint failed: index").
    /// </summary>
    public static bool Violates(DbUpdateException exception, string index) =>
        exception?.InnerException is DbException db && db.Message.Contains(index, StringComparison.Ordinal);

    /// <summary>
    /// The name the migration gives a duplicate: the names that differ only in case keep the one with the lowest id
    /// (it had it first) and the others become <c>{name}~{id}</c>, cut to fit the column. Never a name the game
    /// lets anyone create (only letters and digits), and unique because the id is.
    /// </summary>
    public static string Renamed(string name, uint id, int length)
    {
        ArgumentNullException.ThrowIfNull(name);
        var suffix = "~" + id;
        return name[..Math.Min(name.Length, length - suffix.Length)] + suffix;
    }

    /// <summary>
    /// Before <c>MigrateAsync</c>: if this database still has to run <c>UniqueNamesIgnoreCase</c>, logs every name it
    /// will rename (a migration has no logger). Returns them as (id, name, new name), players first.
    /// </summary>
    public static async Task<IReadOnlyList<(uint Id, string Name, string NewName)>> LogNamesTheMigrationRenamesAsync(
        this GameDbContext db, ILogger logger, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(logger);
        var applied = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
        var pending = await db.Database.GetPendingMigrationsAsync(cancellationToken);
        if (!applied.Any() || !pending.Any(x => x.EndsWith(MIGRATION, StringComparison.Ordinal)))
        {
            return []; // a new database (no rows yet) or already migrated
        }

        // in the database, with its comparison: the same rows the migration's UPDATE renames (on MySQL the column's
        // collation also ignores accents, so "Joao" and "João" are one name there)
#pragma warning disable CA1862 // string.Equals with a comparison does not translate to SQL
        var players = await db.Players.AsNoTracking()
            .Where(p => db.Players.Any(o => o.Name.ToLower() == p.Name.ToLower() && o.Id < p.Id))
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken);
        var guilds = await db.Guilds.AsNoTracking()
            .Where(g => db.Guilds.Any(o => o.Name.ToLower() == g.Name.ToLower() && o.Id < g.Id))
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken);
#pragma warning restore CA1862
        var playerRenames = players.Select(x => (x.Id, x.Name, Renamed(x.Name, x.Id, PLAYER_NAME_LENGTH))).ToList();
        var guildRenames = guilds.Select(x => (x.Id, x.Name, Renamed(x.Name, x.Id, GUILD_NAME_LENGTH))).ToList();
        Log("character", playerRenames);
        Log("guild", guildRenames);
        return [.. playerRenames, .. guildRenames];

        void Log(string kind, List<(uint Id, string Name, string NewName)> renames)
        {
            foreach (var (id, name, newName) in renames)
            {
                logger.LogWarning("Names differ only in case: the {Kind} {Id} \"{Name}\" is renamed to \"{NewName}\" " +
                                  "(the lowest id keeps the name)", kind, id, name, newName);
            }
        }
    }
}
