using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

public class GuildTests(ProviderDatabases databases)
{
    [Fact]
    public async Task AddExperience_CleanAsync()
    {
        var gm = await SetupGuildAsync();
        var guild = await gm.AddExperienceAsync(1, 600_000, TestContext.Current.CancellationToken);
        guild.Should().BeEquivalentTo(new GuildData
        {
            Level = 2,
            Experience = 0,
            MaxMemberCount = 34,
            Members =
            [
                new GuildMemberData
                {
                    Id = 1,
                    Name = "Admin",
                    Level = 99,
                    Class = 0,
                    IsLeader = true,
                    Rank = 1,
                    SpentExperience = 600_000
                }
            ]
        }, cfg => cfg
            .Including(x => x.Level)
            .Including(x => x.Experience)
            .Including(x => x.MaxMemberCount)
            .Including(x => x.Members));
    }

    [Fact]
    public async Task AddExperience_ExistingAsync()
    {
        var gm = await SetupGuildAsync();
        await gm.AddExperienceAsync(1, 300_000, TestContext.Current.CancellationToken);
        var guild = await gm.AddExperienceAsync(1, 600_000, TestContext.Current.CancellationToken);
        guild.Should().BeEquivalentTo(new GuildData
        {
            Level = 2,
            Experience = 300_000,
            MaxMemberCount = 34,
            Members =
            [
                new GuildMemberData
                {
                    Id = 1,
                    Name = "Admin",
                    Level = 99,
                    Class = 0,
                    IsLeader = true,
                    Rank = 1,
                    SpentExperience = 900_000
                }
            ]
        }, cfg => cfg
            .Including(x => x.Level)
            .Including(x => x.Experience)
            .Including(x => x.MaxMemberCount)
            .Including(x => x.Members));
    }

    [Fact]
    public async Task AddExperience_Existing_AddPerfectAsync()
    {
        var gm = await SetupGuildAsync();
        await gm.AddExperienceAsync(1, 300_000, TestContext.Current.CancellationToken);
        var guild = await gm.AddExperienceAsync(1, 300_000, TestContext.Current.CancellationToken);
        guild.Should().BeEquivalentTo(new GuildData
        {
            Level = 2,
            Experience = 0,
            MaxMemberCount = 34,
            Members =
            [
                new GuildMemberData
                {
                    Id = 1,
                    Name = "Admin",
                    Level = 99,
                    Class = 0,
                    IsLeader = true,
                    Rank = 1,
                    SpentExperience = 600_000
                }
            ]
        }, cfg => cfg
            .Including(x => x.Level)
            .Including(x => x.Experience)
            .Including(x => x.MaxMemberCount)
            .Including(x => x.Members));
    }

    [Fact]
    public async Task SetLeader_OtherGuild_DoesNotChangeMemberAsync()
    {
        var gm = await SetupGuildAsync();
        var guild = (await gm.GetGuildForPlayerAsync(1, TestContext.Current.CancellationToken))!;

        (await gm.SetLeaderAsync(guild.Id + 1, 1, false, TestContext.Current.CancellationToken)).Should().BeFalse();
        (await gm.IsLeaderAsync(1, TestContext.Current.CancellationToken)).Should().BeTrue();

        (await gm.SetLeaderAsync(guild.Id, 1, false, TestContext.Current.CancellationToken)).Should().BeTrue();
        (await gm.IsLeaderAsync(1, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteNews_OtherAuthor_IsKeptAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gm = await SetupGuildAsync();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;
        var newsId = await gm.CreateNewsAsync(guild.Id, "hello", 1, ct);

        (await gm.DeleteNewsAsync(guild.Id, newsId, authorId: 2, ct)).Should().BeFalse();
        (await gm.DeleteNewsAsync(guild.Id + 1, newsId, authorId: null, ct)).Should().BeFalse();
        (await gm.GetGuildNewsAsync(guild.Id, ct)).Should().ContainSingle();

        (await gm.DeleteNewsAsync(guild.Id, newsId, authorId: 1, ct)).Should().BeTrue();
        (await gm.GetGuildNewsAsync(guild.Id, ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteNews_AnyAuthor_DeletesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gm = await SetupGuildAsync();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;
        var newsId = await gm.CreateNewsAsync(guild.Id, "hello", 1, ct);

        (await gm.DeleteNewsAsync(guild.Id, newsId, authorId: null, ct)).Should().BeTrue();
        (await gm.GetGuildNewsAsync(guild.Id, ct)).Should().BeEmpty();
    }

    // S1-31/S1-40/S1-43: the penalty ExecuteUpdates and the transactions run on the three providers
    [Theory]
    [InlineData(DatabaseProvider.SQLITE)]
    [InlineData(DatabaseProvider.MYSQL)]
    [InlineData(DatabaseProvider.POSTGRESQL)]
    public async Task RemoveMember_StartsWithdrawPenalty_PersistedUntilDelayPassesAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var services = await SetupServicesAsync(time, provider: provider);
        var gm = services.GetRequiredService<IGuildManager>();
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));

        await gm.RemoveMemberAsync(1, ct);

        // a new scope reads it back from the database, like after a relogin
        using (var scope = services.CreateScope())
        {
            var fresh = ActivatorUtilities.CreateInstance<GuildManager>(scope.ServiceProvider);
            (await fresh.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(1, 0));
        }

        time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromSeconds(1));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(1, 0));
        time.Advance(TimeSpan.FromSeconds(2));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));
    }

    [Theory]
    [InlineData(DatabaseProvider.SQLITE)]
    [InlineData(DatabaseProvider.MYSQL)]
    [InlineData(DatabaseProvider.POSTGRESQL)]
    public async Task RemoveGuild_StartsWithdrawAndOwnerDisbandPenalty_ConfigurableDaysAsync(
        DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var services = await SetupServicesAsync(time, o => o.Guild.DisbandDelayDays = 7, provider);
        var gm = services.GetRequiredService<IGuildManager>();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;

        await gm.RemoveGuildAsync(guild.Id, ct);

        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(1, 7));
        time.Advance(TimeSpan.FromDays(2));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 7));
        time.Advance(TimeSpan.FromDays(5));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));
    }

    // S1-40: a failure between removing and starting the penalty must leave nothing half done.
    // The second step is made to fail with a trigger (see FailBeforeAsync).
    [Theory]
    [InlineData(DatabaseProvider.SQLITE)]
    [InlineData(DatabaseProvider.MYSQL)]
    [InlineData(DatabaseProvider.POSTGRESQL)]
    public async Task RemoveMember_SecondStepFails_MemberStaysAndNoPenaltyAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow), provider: provider);
        var gm = services.GetRequiredService<IGuildManager>();
        // MySQL has no UPDATE OF <column>: any UPDATE of Players fails, and the penalty is the only one here
        await FailBeforeAsync(services.GetRequiredService<GameDbContext>(), provider,
            sqlite: "UPDATE OF GuildWithdrawnAt ON Players",
            mysql: "UPDATE ON Players",
            postgres: "UPDATE OF \"GuildWithdrawnAt\" ON \"Players\"");

        var remove = () => gm.RemoveMemberAsync(1, ct);

        await remove.Should().ThrowAsync<Exception>();
        (await gm.GetGuildForPlayerAsync(1, ct)).Should().NotBeNull("the member must not leave without the penalty");
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));
    }

    [Theory]
    [InlineData(DatabaseProvider.SQLITE)]
    [InlineData(DatabaseProvider.MYSQL)]
    [InlineData(DatabaseProvider.POSTGRESQL)]
    public async Task RemoveGuild_DeleteFails_GuildStaysAndNoPenaltyAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow), provider: provider);
        var gm = services.GetRequiredService<IGuildManager>();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;
        await FailBeforeAsync(services.GetRequiredService<GameDbContext>(), provider,
            sqlite: "DELETE ON Guilds", mysql: "DELETE ON Guilds", postgres: "DELETE ON \"Guilds\"");

        var remove = () => gm.RemoveGuildAsync(guild.Id, ct);

        await remove.Should().ThrowAsync<Exception>();
        (await gm.GetGuildByIdAsync(guild.Id, ct)).Should().NotBeNull();
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0),
            "no penalty for a guild that still exists");
    }

    /// <summary>A trigger that makes the next statement matching <c>BEFORE {event}</c> fail, on each provider</summary>
    private static async Task FailBeforeAsync(GameDbContext db, DatabaseProvider provider, string sqlite,
        string mysql, string postgres)
    {
        var ct = TestContext.Current.CancellationToken;
#pragma warning disable EF1003 // test-only SQL, built from the constants above
        switch (provider)
        {
            case DatabaseProvider.SQLITE:
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_step BEFORE " + sqlite +
                                                     " BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;", ct);
                break;
            case DatabaseProvider.MYSQL:
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_step BEFORE " + mysql +
                                                     " FOR EACH ROW SIGNAL SQLSTATE '45000'" +
                                                     " SET MESSAGE_TEXT = 'simulated failure'", ct);
                break;
            default:
                await db.Database.ExecuteSqlRawAsync("CREATE FUNCTION fail_step() RETURNS trigger LANGUAGE plpgsql" +
                                                     " AS $$ BEGIN RAISE EXCEPTION 'simulated failure'; END $$", ct);
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_step BEFORE " + postgres +
                                                     " FOR EACH ROW EXECUTE FUNCTION fail_step()", ct);
                break;
        }
#pragma warning restore EF1003
    }

    private async Task<IGuildManager> SetupGuildAsync()
    {
        var services = await SetupServicesAsync(new FakeTimeProvider());
        return services.GetRequiredService<IGuildManager>();
    }

    private async Task<ServiceProvider> SetupServicesAsync(TimeProvider time,
        Action<GameOptions>? configure = null, DatabaseProvider provider = DatabaseProvider.SQLITE)
    {
        var connectionString = await databases.NewDatabaseAsync(provider);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(time);
        serviceCollection.Configure<GameOptions>(o => configure?.Invoke(o));
        serviceCollection.AddOptions<DatabaseOptions>(HostingOptions.MODE_GAME).Configure(x =>
        {
            x.Provider = provider;
            x.ConnectionString = connectionString;
        });
        var guildExperienceManager = Substitute.For<IGuildExperienceManager>();
        guildExperienceManager.GetNeededExperience(1).Returns(600_000u);
        guildExperienceManager.GetNeededExperience(2).Returns(1_800_000u);
        guildExperienceManager.GetMaxPlayers(1).Returns((ushort)32);
        guildExperienceManager.GetMaxPlayers(2).Returns((ushort)34);
        guildExperienceManager.GetMaxPlayers(3).Returns((ushort)36);
        guildExperienceManager.MaxLevel.Returns((byte)3);
        var services = serviceCollection
            .AddLogging()
            .AddGameDatabase()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build())
            .AddSingleton(guildExperienceManager)
            .AddSingleton<IGuildManager, GuildManager>()
            .BuildServiceProvider();

        var gm = services.GetRequiredService<IGuildManager>();
        var db = services.GetRequiredService<GameDbContext>();
        await db.Database.MigrateAsync(); // a new database each time; contains admin user
        await gm.CreateGuildAsync("Testificate", 1);
        return services;
    }
}