#pragma warning disable xUnit1051 // short calls on a local database
using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Game.Services;

namespace Game.Tests;

/// <summary>
/// S2-50: who may sanction whom (not your own account, nor one with the same permissions or more) lives in
/// <see cref="RankedSanctions"/>, with the permissions of the game's database, and the commands go through it
/// </summary>
public sealed class SanctionRankTests : IAsyncLifetime
{
    private static readonly Guid None = Guid.NewGuid(), Other = Guid.NewGuid(), Grouped = Guid.NewGuid(),
        OtherGrouped = Guid.NewGuid(), Operator = Guid.NewGuid(), OtherOperator = Guid.NewGuid();
    private readonly string _file = $"{Guid.NewGuid()}.testdb";
    private readonly ISanctionService _inner = Substitute.For<ISanctionService>();
    private ServiceProvider _services = null!;
    private RankedSanctions _ranked = null!;

    public async ValueTask InitializeAsync()
    {
        var env = Substitute.For<IHostEnvironment>();
        _services = new ServiceCollection().AddLogging()
            .AddSingleton(env)
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, o =>
            {
                o.ConnectionString = $"Data Source={_file};";
                o.Provider = DatabaseProvider.SQLITE;
            })
            .BuildServiceProvider();
        var db = _services.GetRequiredService<GameDbContext>();
        await db.Database.MigrateAsync();
        var group = new PermGroup { Id = Guid.NewGuid(), Name = "Moderador" };
        db.PermissionGroups.Add(group);
        uint id = 100;
        foreach (var account in new[] { None, Other, Grouped, OtherGrouped, Operator, OtherOperator })
        {
            db.Players.Add(new Player
            {
                Id = ++id, AccountId = account, Name = $"P{id}", Empire = EEmpire.SHINSOO, CreatedAt = default,
                UpdatedAt = default, PlayerClass = 0, SkillGroup = 0, PlayTime = 0, Level = 1, Experience = 0, Gold = 0,
                St = 0, Ht = 0, Dx = 0, Iq = 0, PositionX = 0, PositionY = 0, Health = 1, Mana = 1, Stamina = 0,
                BodyPart = 0, HairPart = 0, GivenStatusPoints = 0, AvailableStatusPoints = 0, AvailableSkillPoints = 0
            });
        }

        await db.SaveChangesAsync();
        db.PermissionUsers.AddRange(
            new PermUser { GroupId = group.Id, PlayerId = 103 }, new PermUser { GroupId = group.Id, PlayerId = 104 },
            new PermUser { GroupId = PermGroup.OperatorGroup, PlayerId = 105 },
            new PermUser { GroupId = PermGroup.OperatorGroup, PlayerId = 106 });
        await db.SaveChangesAsync();
        _ranked = new RankedSanctions(_inner, db);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { nameof(Operator), nameof(Operator) }, // its own account
        { nameof(Operator), nameof(OtherOperator) }, // the same permissions
        { nameof(Grouped), nameof(OtherGrouped) },
        { nameof(Grouped), nameof(Operator) }, // more
        { nameof(None), nameof(Grouped) },
        { nameof(None), nameof(Other) }, // nobody has permissions here: not even a player over a player
    };

    public static TheoryData<string, string> Allowed => new()
    {
        { nameof(Operator), nameof(Grouped) },
        { nameof(Operator), nameof(None) },
        { nameof(Grouped), nameof(None) },
    };

    private static Guid Account(string name) => name switch
    {
        nameof(None) => None, nameof(Other) => Other, nameof(Grouped) => Grouped, nameof(OtherGrouped) => OtherGrouped,
        nameof(Operator) => Operator, _ => OtherOperator,
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task ApplyAndLift_AreRefused_AndNothingReachesTheAuthServerAsync(string author, string target)
    {
        var apply = () => _ranked.ApplyAsync(Account(author), "GM", Account(target), SanctionKind.BAN, "x");
        var lift = () => _ranked.LiftAllAsync(Account(author), "GM", Account(target));

        await apply.Should().ThrowAsync<SanctionNotAllowedException>();
        await lift.Should().ThrowAsync<SanctionNotAllowedException>();
        _inner.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    public async Task ApplyAndLift_GoThrough_ToAnAccountWithLessPermissionAsync(string author, string target)
    {
        await _ranked.ApplyAsync(Account(author), "GM", Account(target), SanctionKind.SUSPEND, "x");
        await _ranked.LiftAllAsync(Account(author), "GM", Account(target));

        await _inner.Received(1).ApplyAsync(Account(target), SanctionKind.SUSPEND, "x", "GM", null,
            Arg.Any<Guid?>(), Arg.Any<CancellationToken>());
        await _inner.Received(1).LiftAllAsync(Account(target), "GM", null, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnAuthorWithoutAnAccount_IsRefusedAsync()
    {
        var apply = () => _ranked.ApplyAsync(null, "GM", None, SanctionKind.BAN, "x");

        await apply.Should().ThrowAsync<SanctionNotAllowedException>();
    }
}
