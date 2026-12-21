using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantumCore.Game.Persistence;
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
using QuantumCore.API.Game.Types;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

public class GuildTests(TestDatabases databases)
{
    [Fact]
    public async Task AddExperience_CleanAsync()
    {
        var gm = await SetupGuildAsync();
        await gm.AddExperienceAsync(1, 1, 600_000, TestContext.Current.CancellationToken);
        var guild = await gm.GetGuildForPlayerAsync(1, TestContext.Current.CancellationToken);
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
        await gm.AddExperienceAsync(1, 1, 300_000, TestContext.Current.CancellationToken);
        await gm.AddExperienceAsync(1, 1, 600_000, TestContext.Current.CancellationToken);
        var guild = await gm.GetGuildForPlayerAsync(1, TestContext.Current.CancellationToken);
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
        await gm.AddExperienceAsync(1, 1, 300_000, TestContext.Current.CancellationToken);
        await gm.AddExperienceAsync(1, 1, 300_000, TestContext.Current.CancellationToken);
        var guild = await gm.GetGuildForPlayerAsync(1, TestContext.Current.CancellationToken);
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

    // Absorb: the levels of the test table are 600 000 and 1 800 000, level 3 is the last
    [Theory]
    [InlineData(1, 0, 100u, 1, 100u, 100u)]
    [InlineData(1, 500_000, 100_000u, 2, 0u, 100_000u)]
    [InlineData(1, 0, 700_000u, 2, 100_000u, 700_000u)]
    [InlineData(1, 0, 3_000_000u, 3, 0u, 2_400_000u)] // what does not fit is not taken
    [InlineData(3, 0, 1_000u, 3, 0u, 0u)] // no row for level 3: the maximum
    public void Absorb_TakesOnlyWhatFitsAsync(byte level, uint experience, uint amount, int newLevel,
        uint newExperience, uint used)
    {
        var table = Substitute.For<IGuildExperienceManager>();
        table.GetNeededExperience(1).Returns(600_000u);
        table.GetNeededExperience(2).Returns(1_800_000u);

        GuildManager.Absorb(table, level, experience, amount).Should()
            .Be(((byte)newLevel, newExperience, used));
    }

    // The donations of two members at once, each in its own scope and connection: none is lost, on every provider
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AddExperience_TwoMembersAtOnce_NoDonationIsLostAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow),
            database: (provider, await databases.CreateAsync(provider)));
        var db = services.GetRequiredService<GameDbContext>();
        var guildId = (await services.GetRequiredService<IGuildManager>().GetGuildForPlayerAsync(1, ct))!.Id;
        db.Players.Add(new Player
        {
            Id = 2, AccountId = Guid.NewGuid(), Name = "Doador2", Empire = EEmpire.SHINSOO, CreatedAt = default,
            UpdatedAt = default, PlayerClass = 0, SkillGroup = 0, PlayTime = 0, Level = 1, Experience = 0, Gold = 0,
            St = 0, Ht = 0, Dx = 0, Iq = 0, PositionX = 0, PositionY = 0, Health = 1, Mana = 1, Stamina = 0,
            BodyPart = 0, HairPart = 0, GivenStatusPoints = 0, AvailableStatusPoints = 0, AvailableSkillPoints = 0
        });
        db.GuildMembers.Add(new QuantumCore.Game.Persistence.Entities.Guilds.GuildMember
            { PlayerId = 2, GuildId = guildId, RankPosition = GuildConstants.DEFAULT_JOIN_RANK });
        await db.SaveChangesAsync(ct);

        async Task DonateAsync(uint player)
        {
            for (var i = 0; i < 10; i++)
            {
                using var scope = services.CreateScope();
                await ActivatorUtilities.CreateInstance<GuildManager>(scope.ServiceProvider)
                    .AddExperienceAsync(player, guildId, 1_000, ct);
            }
        }

        await Task.WhenAll(Task.Run(() => DonateAsync(1), ct), Task.Run(() => DonateAsync(2), ct));

        using var check = services.CreateScope();
        var guild = (await ActivatorUtilities.CreateInstance<GuildManager>(check.ServiceProvider)
            .GetGuildByIdAsync(guildId, ct))!;
        guild.Experience.Should().Be(20_000);
        guild.Members.Select(x => x.SpentExperience).Should().Equal(10_000, 10_000);
    }

    [Fact]
    public async Task AddExperience_TheMaximumLevel_TakesWhatFitsAndNothingMoreAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gm = await SetupGuildAsync();

        // level 1 needs 600 000, level 2 1 800 000, and level 3 is the last: 2 400 000 take it there
        (await gm.AddExperienceAsync(1, 1, 3_000_000, ct)).Should().Be(2_400_000);
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;
        (guild.Level, guild.Experience, guild.MaxMemberCount).Should().Be((3, 0u, (ushort)36));
        guild.Members.Single().SpentExperience.Should().Be(2_400_000);

        (await gm.AddExperienceAsync(1, 1, 100, ct)).Should().Be(0);
    }

    // The commit is the one step whose result can be unknown: it failed after it landed. On every provider.
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AddExperience_WhenTheConnectionFailsAtTheCommit_TheResultIsNotKnownAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var commits = new CommitHook();
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow),
            database: (provider, await databases.CreateAsync(provider)), interceptors: commits);
        var gm = services.GetRequiredService<IGuildManager>();
        commits.After = () => throw new IOException("connection lost");

        var add = () => gm.AddExperienceAsync(1, 1, 1_000, ct);

        await add.Should().ThrowExactlyAsync<WriteOutcomeUnknownException>();
        (await gm.GetGuildByIdAsync(1, ct))!.Experience.Should().Be(1_000, "the commit did land");
    }

    // A command that fails before the commit: its own exception comes out and nothing of the donation is left
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AddExperience_WhenACommandFails_TheExceptionComesOutAndNothingChangesAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var failures = new WriteFailures();
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow),
            database: (provider, await databases.CreateAsync(provider)), interceptors: failures);
        var gm = services.GetRequiredService<IGuildManager>();
        await gm.AddExperienceAsync(1, 1, 1_000, ct);
        failures.On("UPDATE", "GuildMembers"); // after the lock and the reads, before the guild's own update

        var add = () => gm.AddExperienceAsync(1, 1, 2_000, ct);

        (await add.Should().ThrowAsync<Exception>()).Which.Should().NotBeOfType<WriteOutcomeUnknownException>();
        failures.Stop();
        var guild = (await gm.GetGuildByIdAsync(1, ct))!;
        guild.Experience.Should().Be(1_000);
        guild.Members.Single().SpentExperience.Should().Be(1_000);
    }

    [Fact]
    public async Task AddExperience_ForAPlayerWithoutGuild_TakesNothingAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gm = await SetupGuildAsync();
        await gm.RemoveMemberAsync(1, ct);

        (await gm.AddExperienceAsync(1, 1, 100, ct)).Should().Be(0);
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

    // S1-43: the penalties are ExecuteUpdate of a DateTime, compared a second either side of the delay: on the three
    // providers (precision, UTC kind)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task RemoveMember_StartsWithdrawPenalty_PersistedUntilDelayPassesAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var services = await SetupServicesAsync(time, database: (provider, await databases.CreateAsync(provider)));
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
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task RemoveGuild_StartsWithdrawAndOwnerDisbandPenalty_ConfigurableDaysAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var services = await SetupServicesAsync(time, o => o.Guild.DisbandDelayDays = 7,
            (provider, await databases.CreateAsync(provider)));
        var gm = services.GetRequiredService<IGuildManager>();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;

        await gm.RemoveGuildAsync(guild.Id, ct);

        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(1, 7));
        time.Advance(TimeSpan.FromDays(2));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 7));
        time.Advance(TimeSpan.FromDays(5));
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));
    }

    // S2-07 (review of #167): two accepts for the last slot at once; one gets in, the guild stays at its maximum
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AddMember_TwoAtOnceForTheLastSlot_OnlyOneGetsInAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow),
            database: (provider, await databases.CreateAsync(provider)));
        var db = services.GetRequiredService<GameDbContext>();
        var guildId = (await services.GetRequiredService<IGuildManager>().GetGuildForPlayerAsync(1, ct))!.Id;
        await db.Guilds.Where(x => x.Id == guildId)
            .ExecuteUpdateAsync(x => x.SetProperty(g => g.MaxMemberCount, (ushort)2), ct); // Admin + one slot
        foreach (var id in new uint[] { 2, 3 })
        {
            db.Players.Add(new Player
            {
                Id = id, AccountId = Guid.NewGuid(), Name = $"Vaga{id}", Empire = EEmpire.SHINSOO,
                CreatedAt = default, UpdatedAt = default, PlayerClass = 0, SkillGroup = 0, PlayTime = 0, Level = 1,
                Experience = 0, Gold = 0, St = 0, Ht = 0, Dx = 0, Iq = 0, PositionX = 0, PositionY = 0, Health = 1,
                Mana = 1, Stamina = 0, BodyPart = 0, HairPart = 0, GivenStatusPoints = 0, AvailableStatusPoints = 0,
                AvailableSkillPoints = 0
            });
        }

        await db.SaveChangesAsync(ct);

        // each accept in its own scope (its own context and connection), as two packets of two players
        using var scopeA = services.CreateScope();
        using var scopeB = services.CreateScope();
        var a = ActivatorUtilities.CreateInstance<GuildManager>(scopeA.ServiceProvider);
        var b = ActivatorUtilities.CreateInstance<GuildManager>(scopeB.ServiceProvider);
        var joined = await Task.WhenAll(
            Task.Run(() => a.AddMemberAsync(guildId, 2, GuildConstants.DEFAULT_JOIN_RANK, ct), ct),
            Task.Run(() => b.AddMemberAsync(guildId, 3, GuildConstants.DEFAULT_JOIN_RANK, ct), ct));

        joined.Count(x => x).Should().Be(1);
        using var check = services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<GameDbContext>().GuildMembers
            .CountAsync(x => x.GuildId == guildId, ct)).Should().Be(2, "a full guild stays full");
    }

    // S1-40: a failure between removing and starting the penalty must leave nothing half done.
    // The second step is made to fail with a SQLite trigger.
    [Fact]
    public async Task RemoveMember_SecondStepFails_MemberStaysAndNoPenaltyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var gm = services.GetRequiredService<IGuildManager>();
        await services.GetRequiredService<GameDbContext>().Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_penalty BEFORE UPDATE OF GuildWithdrawnAt ON Players " +
            "BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;", ct);

        var remove = () => gm.RemoveMemberAsync(1, ct);

        await remove.Should().ThrowAsync<Exception>();
        (await gm.GetGuildForPlayerAsync(1, ct)).Should().NotBeNull("the member must not leave without the penalty");
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0));
    }

    [Fact]
    public async Task RemoveGuild_DeleteFails_GuildStaysAndNoPenaltyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = await SetupServicesAsync(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var gm = services.GetRequiredService<IGuildManager>();
        var guild = (await gm.GetGuildForPlayerAsync(1, ct))!;
        await services.GetRequiredService<GameDbContext>().Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_disband BEFORE DELETE ON Guilds " +
            "BEGIN SELECT RAISE(ABORT, 'simulated failure'); END;", ct);

        var remove = () => gm.RemoveGuildAsync(guild.Id, ct);

        await remove.Should().ThrowAsync<Exception>();
        (await gm.GetGuildByIdAsync(guild.Id, ct)).Should().NotBeNull();
        (await gm.GetJoinPenaltyAsync(1, ct)).Should().Be(new GuildJoinPenalty(0, 0),
            "no penalty for a guild that still exists");
    }

    private static async Task<IGuildManager> SetupGuildAsync()
    {
        var services = await SetupServicesAsync(new FakeTimeProvider());
        return services.GetRequiredService<IGuildManager>();
    }

    /// <param name="database">Provider and connection string; the SQLite test.db by default</param>
    private static async Task<ServiceProvider> SetupServicesAsync(TimeProvider time,
        Action<GameOptions>? configure = null, (DatabaseProvider Provider, string ConnectionString)? database = null,
        params IInterceptor[] interceptors)
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(time);
        serviceCollection.Configure<GameOptions>(o => configure?.Invoke(o));
        serviceCollection.AddOptions<DatabaseOptions>(HostingOptions.MODE_GAME).Configure(x =>
        {
            x.Provider = database?.Provider ?? DatabaseProvider.SQLITE;
            x.ConnectionString = database?.ConnectionString ?? "Data Source=test.db";
        });
        var guildExperienceManager = Substitute.For<IGuildExperienceManager>();
        guildExperienceManager.GetNeededExperience(1).Returns(600_000u);
        guildExperienceManager.GetNeededExperience(2).Returns(1_800_000u);
        guildExperienceManager.GetMaxPlayers(1).Returns((ushort)32);
        guildExperienceManager.GetMaxPlayers(2).Returns((ushort)34);
        guildExperienceManager.GetMaxPlayers(3).Returns((ushort)36);
        guildExperienceManager.MaxLevel.Returns((byte)3);
        foreach (var interceptor in interceptors) serviceCollection.AddSingleton(interceptor);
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
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync(); // contains admin user
        await gm.CreateGuildAsync("Testificate", 1);
        return services;
    }
}