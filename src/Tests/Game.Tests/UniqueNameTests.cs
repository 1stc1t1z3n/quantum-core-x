using AwesomeAssertions;
using Core.Persistence;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Select;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// Character and guild names are unique ignoring case in the database itself (migration UniqueNamesIgnoreCase), on
/// the three providers: the name check before a create cannot stop two creates that pass it at the same time.
/// </summary>
public class UniqueNameTests(TestDatabases databases)
{
    private static readonly string[] DuplicateNames =
        ["Caixa", "CAIXA", "Outro", "caixa", "Abcdefghijklmnopqrstuvwx", "ABCDEFGHIJKLMNOPQRSTUVWX"];

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task TwoCharacterCreatesAtOnce_NamesDifferOnlyInCase_OneGetsNameInUseAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildAsync(provider);
        await using var a = services.CreateAsyncScope();
        await using var b = services.CreateAsyncScope();
        var first = a.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        var second = b.ServiceProvider.GetRequiredService<IDbPlayerRepository>();

        var results = await Task.WhenAll(
            Record.ExceptionAsync(() => first.CreateAsync(Player("Caixa"))).AsTask(),
            Record.ExceptionAsync(() => second.CreateAsync(Player("CAIXA"))).AsTask());

        results.Count(x => x is null).Should().Be(1);
        results.Should().ContainSingle(x => x != null).Which.Should().BeOfType<NameInUseException>();
        var db = a.ServiceProvider.GetRequiredService<GameDbContext>();
        (await db.Players.Select(x => x.Name).ToListAsync(ct))
            .Count(x => x.Equals("caixa", StringComparison.OrdinalIgnoreCase)).Should().Be(1);

        // the refused create left nothing behind in its scope: the next one there is written
        var loser = results[0] is null ? second : first;
        await loser.CreateAsync(Player("Outro"));
        (await db.Players.CountAsync(x => x.Name == "Outro", ct)).Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task TwoGuildCreatesAtOnce_NamesDifferOnlyInCase_OneGetsNameInUseAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildAsync(provider);
        await using var a = services.CreateAsyncScope();
        await using var b = services.CreateAsyncScope();
        var leaderA = Player("LeaderA");
        var leaderB = Player("LeaderB");
        await a.ServiceProvider.GetRequiredService<IDbPlayerRepository>().CreateAsync(leaderA);
        await a.ServiceProvider.GetRequiredService<IDbPlayerRepository>().CreateAsync(leaderB);
        var first = Guilds(a);
        var second = Guilds(b);

        var results = await Task.WhenAll(
            Record.ExceptionAsync(() => first.CreateGuildAsync("Lobos", leaderA.Id, ct)).AsTask(),
            Record.ExceptionAsync(() => second.CreateGuildAsync("LOBOS", leaderB.Id, ct)).AsTask());

        results.Count(x => x is null).Should().Be(1);
        results.Should().ContainSingle(x => x != null).Which.Should().BeOfType<NameInUseException>();
        var db = a.ServiceProvider.GetRequiredService<GameDbContext>();
        (await db.Guilds.CountAsync(ct)).Should().Be(1);
        var loserLeader = results[0] is null ? leaderB : leaderA;
        (await db.Players.Where(x => x.Id == loserLeader.Id).Select(x => x.GuildId).SingleAsync(ct)).Should().BeNull();
        (await db.GuildMembers.CountAsync(x => x.PlayerId == loserLeader.Id, ct)).Should().Be(0);

        // the refused create left nothing behind in its scope: the next one there is written
        var loser = results[0] is null ? second : first;
        await loser.CreateGuildAsync("Ursos", loserLeader.Id, ct);
        (await db.Guilds.CountAsync(ct)).Should().Be(2);
    }

    /// <summary>
    /// A database from before the index, with names that differ only in case: the migration does not fail; the
    /// lowest id keeps each name, the others become name~id (cut to fit), exactly as the host logged before migrating.
    /// Only the index migration is undone (<see cref="UndoIndexMigrationAsync"/>): the repository writes every column
    /// of today's model, and a newer migration adds one to Players (S2-06).
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Migration_OverExistingDuplicates_RenamesThemAndAddsTheIndexAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildAsync(provider, migrate: false);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var migrations = db.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(x => x.EndsWith("_UniqueNamesIgnoreCase", StringComparison.Ordinal));
        await db.Database.MigrateAsync(ct);
        await UndoIndexMigrationAsync(db, migrations[index], ct);

        var repository = scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        var players = DuplicateNames.Select(Player).ToArray();
        foreach (var player in players)
        {
            await repository.CreateAsync(player);
        }

        var guilds = Guilds(scope);
        var lobos = await guilds.CreateGuildAsync("Lobos", players[0].Id, ct);
        var lobosUpper = await guilds.CreateGuildAsync("LOBOS", players[1].Id, ct);
        var longName = await guilds.CreateGuildAsync("Abcdefghijkl", players[2].Id, ct);
        var longUpper = await guilds.CreateGuildAsync("ABCDEFGHIJKL", players[3].Id, ct);

        var renames = await db.LogNamesTheMigrationRenamesAsync(NullLogger.Instance, ct);
        await db.Database.MigrateAsync(ct);

        renames.Should().Equal(
            (players[1].Id, "CAIXA", $"CAIXA~{players[1].Id}"),
            (players[3].Id, "caixa", $"caixa~{players[3].Id}"),
            (players[5].Id, "ABCDEFGHIJKLMNOPQRSTUVWX", UniqueNames.Renamed("ABCDEFGHIJKLMNOPQRSTUVWX", players[5].Id, 24)),
            (lobosUpper.Id, "LOBOS", $"LOBOS~{lobosUpper.Id}"),
            (longUpper.Id, "ABCDEFGHIJKL", UniqueNames.Renamed("ABCDEFGHIJKL", longUpper.Id, 12)));
        renames[2].NewName.Should().HaveLength(24);
        renames[4].NewName.Should().HaveLength(12);

        var playerNames = await db.Players.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var guildNames = await db.Guilds.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        playerNames[players[0].Id].Should().Be("Caixa", "the lowest id keeps the name");
        playerNames[players[2].Id].Should().Be("Outro");
        playerNames[players[4].Id].Should().Be("Abcdefghijklmnopqrstuvwx");
        guildNames[lobos.Id].Should().Be("Lobos");
        guildNames[longName.Id].Should().Be("Abcdefghijkl");
        foreach (var (id, _, newName) in renames.Take(3)) playerNames[id].Should().Be(newName);
        foreach (var (id, _, newName) in renames.Skip(3)) guildNames[id].Should().Be(newName);
        playerNames.Values.Concat(guildNames.Values).Count(x => x.Contains('~', StringComparison.Ordinal))
            .Should().Be(renames.Count, "the migration renames exactly what the host logged");

        // and the index is there now
        await repository.Invoking(x => x.CreateAsync(Player("cAiXa"))).Should().ThrowAsync<NameInUseException>();
        await Guilds(scope).Invoking(x => x.CreateGuildAsync("lobos", players[4].Id, ct))
            .Should().ThrowAsync<NameInUseException>();
        (await db.LogNamesTheMigrationRenamesAsync(NullLogger.Instance, ct)).Should().BeEmpty("already migrated");

        // Down drops the indexes: names that differ only in case are accepted again (the renames stay)
        await UndoIndexMigrationAsync(db, migrations[index], ct);
        await repository.CreateAsync(Player("cAiXa"));
        await Guilds(scope).CreateGuildAsync("lobos", players[4].Id, ct);
        // compared here, not in SQL: MySQL's = ignores case
        var afterDown = await db.Players.AsNoTracking().Select(x => x.Name).ToListAsync(ct);
        afterDown.Should().Contain(["Caixa", "cAiXa", renames[0].NewName]);
        (await db.Guilds.AsNoTracking().Select(x => x.Name).ToListAsync(ct)).Should().Contain(["Lobos", "lobos"]);
    }

    /// <summary>
    /// The write-behind player update leaves the name alone: a copy cached before the migration renamed it (here the
    /// name another character has, ignoring case) neither writes the old name back nor is dead-lettered by the index
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SavePlayer_WithAStaleName_KeepsTheNameInTheDatabaseAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = await BuildAsync(provider);
        await using var scope = services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        await repository.CreateAsync(Player("Caixa"));
        var renamed = Player("Caixa~2");
        await repository.CreateAsync(renamed);
        var queue = services.GetRequiredService<WriteBehindQueue>();

        var stale = (await repository.GetPlayerAsync(renamed.Id))!;
        stale.Name = "CAIXA";
        stale.Level = 5;
        await repository.SetPlayerAsync(stale);

        queue.DeadLettered.Should().Be(0);
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var row = await db.Players.AsNoTracking().SingleAsync(x => x.Id == renamed.Id, ct);
        row.Name.Should().Be("Caixa~2");
        row.Level.Should().Be(5, "the rest of the update is written");
    }

    /// <summary>The create that loses the race answers like the name check: name in use, the connection stays</summary>
    [Fact]
    public async Task CreateCharacter_NameTakenByARacingCreate_AnswersNameInUseAsync()
    {
        var players = Substitute.For<IPlayerManager>();
        players.CreateAsync(Arg.Any<Guid>(), "Caixa", Arg.Any<EPlayerClassGendered>(), Arg.Any<byte>())
            .ThrowsAsync(new NameInUseException());
        var connection = Substitute.For<IGameConnection>();
        connection.AccountId.Returns(Guid.NewGuid());

        await new CreateCharacterHandler(NullLogger<CreateCharacterHandler>.Instance, Substitute.For<IWorld>(), players)
            .ExecuteAsync(new GamePacketContext<CreateCharacter>(new CreateCharacter { Name = "Caixa" }, connection),
                TestContext.Current.CancellationToken);

        connection.Received(1).Send(Arg.Any<CreateCharacterFailure>());
        connection.DidNotReceive().Send(Arg.Any<CreateCharacterSuccess>());
        connection.DidNotReceiveWithAnyArgs().Close();
    }

    // The migration's Down run by hand and its history row deleted, the newer migrations kept: MigrateAsync runs it
    // again on its own
    private static async Task UndoIndexMigrationAsync(GameDbContext db, string id, CancellationToken ct)
    {
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations[id], db.Database.ProviderName!);
        foreach (var command in db.GetService<IMigrationsSqlGenerator>().Generate(migration.DownOperations))
        {
            await db.Database.ExecuteSqlRawAsync(command.CommandText, ct);
        }

        await db.Database.ExecuteSqlRawAsync(db.GetService<IHistoryRepository>().GetDeleteScript(id), ct);
    }

    private static PlayerData Player(string name) => new() { AccountId = Guid.NewGuid(), Name = name };

    private static GuildManager Guilds(AsyncServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<GameDbContext>(), Substitute.For<IGuildExperienceManager>(),
            TimeProvider.System, Options.Create(new GameOptions()));

    private async Task<ServiceProvider> BuildAsync(DatabaseProvider provider, bool migrate = true)
    {
        var connectionString = await databases.CreateAsync(provider);
        var services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = provider;
            })
            .BuildServiceProvider();
        if (migrate)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<GameDbContext>().Database
                .MigrateAsync(TestContext.Current.CancellationToken);
        }

        return services;
    }
}
