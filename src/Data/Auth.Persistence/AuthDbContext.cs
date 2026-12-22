using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.Auth.Persistence.Entities;

namespace QuantumCore.Auth.Persistence;

public abstract class AuthDbContext : DbContext
{
    private readonly ILoggerFactory _loggerFactory;
    public DbSet<Account> Accounts { get; set; } = null!;
    public DbSet<AccountStatus> AccountStatus { get; set; } = null!;
    public DbSet<AccountSanction> AccountSanctions { get; set; } = null!;
    public DbSet<AccountCode> AccountCodes { get; set; } = null!;
    public DbSet<EmailOutboxEntry> EmailOutbox { get; set; } = null!;
    public DbSet<AccountEvent> AccountEvents { get; set; } = null!;
    public DbSet<PasswordResetRequest> PasswordResetRequests { get; set; } = null!;

    protected AuthDbContext(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    /// <summary>
    /// Outside Development, replaces the public password of the seeded account admin (the migrations create it in
    /// every environment) by the hash of a random secret nobody knows, so nobody can log in with admin/admin.
    /// Only touches the row while it still has the seeded hash: a password the operator changed is kept, and the
    /// second call changes nothing. Development is left alone (dotnet run, Aspire and the E2E tests log in with it).
    /// Returns the number of rows changed.
    /// </summary>
    public async Task<int> LockSeedAccountOutsideDevelopmentAsync(IHostEnvironment hostEnvironment,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(hostEnvironment);
        if (hostEnvironment.IsDevelopment())
        {
            return 0;
        }

        var seedHash = Account.SeedPasswordHash; // a variable, not the constant: EF sends it as a parameter, not logged
        var unusable = BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var changed = await Accounts
            .Where(x => x.Id == Account.SeedAccountId && x.Password == seedHash)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Password, unusable), token);
        if (changed > 0)
        {
            _loggerFactory.CreateLogger<AuthDbContext>().LogWarning(
                "Locked the seeded account admin: its password is public and the environment is not Development");
        }

        return changed;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        optionsBuilder.UseLoggerFactory(_loggerFactory);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        Account.Configure(modelBuilder.Entity<Account>(), Database);
        Entities.AccountStatus.Configure(modelBuilder.Entity<AccountStatus>(), Database);
        AccountSanction.Configure(modelBuilder.Entity<AccountSanction>(), Database);
        AccountCode.Configure(modelBuilder.Entity<AccountCode>(), Database);
        EmailOutboxEntry.Configure(modelBuilder.Entity<EmailOutboxEntry>(), Database);
        AccountEvent.Configure(modelBuilder.Entity<AccountEvent>(), Database);
        PasswordResetRequest.Configure(modelBuilder.Entity<PasswordResetRequest>(), Database);
    }
}