using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Entities.Guilds;

namespace QuantumCore.Game.Persistence;

public abstract class GameDbContext : DbContext
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly IHostEnvironment _hostEnvironment;
    private readonly IInterceptor[] _interceptors;

    /// <param name="interceptors">Registered in DI (none in production; the tests use one to refuse writes).
    /// Any <see cref="IInterceptor"/> in DI, also one a plugin registers, sees every command on the game database:
    /// plugins are trusted code, but this is the door to every read and write.</param>
    protected GameDbContext(ILoggerFactory loggerFactory, IHostEnvironment hostEnvironment,
        IEnumerable<IInterceptor> interceptors)
    {
        _loggerFactory = loggerFactory;
        _hostEnvironment = hostEnvironment;
        _interceptors = [.. interceptors];
    }

    public DbSet<Player> Players { get; set; } = null!;
    public DbSet<PlayerSkill> PlayerSkills { get; set; } = null!;
    public DbSet<PlayerQuickSlot> PlayerQuickSlots { get; set; } = null!;
    public DbSet<PlayerAffect> PlayerAffects { get; set; } = null!;
    public DbSet<PlayerQuest> PlayerQuests { get; set; } = null!;
    public DbSet<PlayerQuestFlag> PlayerQuestFlags { get; set; } = null!;
    public DbSet<DeletedPlayer> DeletedPlayers { get; set; } = null!;
    public DbSet<Item> Items { get; set; } = null!;
    public DbSet<ItemMovement> ItemMovements { get; set; } = null!;
    public DbSet<YangMovement> YangMovements { get; set; } = null!;
    public DbSet<PermAuth> Permissions { get; set; } = null!;
    public DbSet<PermGroup> PermissionGroups { get; set; } = null!;
    public DbSet<PermUser> PermissionUsers { get; set; } = null!;
    public DbSet<GmCommandLogEntry> GmCommandLog { get; set; } = null!;
    public DbSet<ManagementCommandEntry> ManagementCommands { get; set; } = null!;
    public DbSet<Guild> Guilds { get; set; }
    public DbSet<GuildRank> GuildRanks { get; set; }
    public DbSet<GuildMember> GuildMembers { get; set; }
    public DbSet<GuildNews> GuildNews { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        DeletedPlayer.Configure(modelBuilder.Entity<DeletedPlayer>(), Database);
        Player.Configure(modelBuilder.Entity<Player>(), Database);
        PlayerSkill.Configure(modelBuilder.Entity<PlayerSkill>(), Database);
        PlayerQuickSlot.Configure(modelBuilder.Entity<PlayerQuickSlot>(), Database);
        PlayerAffect.Configure(modelBuilder.Entity<PlayerAffect>(), Database);
        PlayerQuest.Configure(modelBuilder.Entity<PlayerQuest>(), Database);
        PlayerQuestFlag.Configure(modelBuilder.Entity<PlayerQuestFlag>(), Database);
        Item.Configure(modelBuilder.Entity<Item>(), Database);
        ItemMovement.Configure(modelBuilder.Entity<ItemMovement>(), Database);
        YangMovement.Configure(modelBuilder.Entity<YangMovement>(), Database);
        PermAuth.Configure(modelBuilder.Entity<PermAuth>(), Database);
        PermGroup.Configure(modelBuilder.Entity<PermGroup>(), Database);
        PermUser.Configure(modelBuilder.Entity<PermUser>(), Database);

        GmCommandLogEntry.Configure(modelBuilder.Entity<GmCommandLogEntry>(), Database);
        ManagementCommandEntry.Configure(modelBuilder.Entity<ManagementCommandEntry>(), Database);

        Guild.Configure(modelBuilder.Entity<Guild>(), Database);
        GuildMember.Configure(modelBuilder.Entity<GuildMember>(), Database);
        GuildRank.Configure(modelBuilder.Entity<GuildRank>(), Database);
        Entities.Guilds.GuildNews.Configure(modelBuilder.Entity<GuildNews>(), Database);
    }

    /// <summary>
    /// Outside Development, removes the seeded character "Admin" (PID 1, account admin/admin) from the Operator
    /// group: the migrations seed it in every environment and it is a GM with a known password. Runs on every
    /// start, so granting Operator to PID 1 again outside Development does not last.
    /// Returns the number of rows removed (0 in Development or if it was already gone).
    /// </summary>
    public async Task<int> RevokeSeedOperatorOutsideDevelopmentAsync(CancellationToken token = default)
    {
        if (_hostEnvironment.IsDevelopment())
        {
            return 0;
        }

        var removed = await PermissionUsers
            .Where(x => x.PlayerId == PermUser.SeedOperatorPlayerId && x.GroupId == PermGroup.OperatorGroup)
            .ExecuteDeleteAsync(token);
        if (removed > 0)
        {
            _loggerFactory.CreateLogger<GameDbContext>().LogWarning(
                "Removed the seeded character Admin (PID {PlayerId}) from the Operator group: not in Development",
                PermUser.SeedOperatorPlayerId);
        }

        return removed;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        if (_hostEnvironment.IsDevelopment())
        {
            optionsBuilder.ConfigureWarnings(w => w.Throw(RelationalEventId.MultipleCollectionIncludeWarning));
        }

        // Every provider calls this first (logger, Development warnings, the interceptors from DI, once)
        optionsBuilder.UseLoggerFactory(_loggerFactory);
        if (_interceptors.Length > 0) optionsBuilder.AddInterceptors(_interceptors);
    }
}