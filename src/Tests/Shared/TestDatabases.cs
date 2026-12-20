using System.Data.Common;
using Core.Persistence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using QuantumCore.Tests;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;
using Xunit.v3;

[assembly: AssemblyFixture(typeof(TestDatabases))]

namespace QuantumCore.Tests;

/// <summary>
/// The three database providers for tests that must behave the same on all of them (types, precision, transactions).
/// One MySQL and one PostgreSQL container per test assembly, started on first use, on 127.0.0.1 only
/// (<see cref="LoopbackContainers"/>); each <see cref="CreateAsync"/> is a new empty database. Without Docker, the
/// MySQL and PostgreSQL cases are skipped with the reason, not failed (CI has Docker).
/// </summary>
public sealed class TestDatabases : IAsyncDisposable
{
    // the images of MigrateTests (official Docker Hub images)
    private const string MYSQL_IMAGE = "mysql:9.7.2";
    private const string POSTGRES_IMAGE = "postgres:18.4-alpine3.24";

    public static TheoryData<DatabaseProvider> All =>
        [DatabaseProvider.SQLITE, DatabaseProvider.MYSQL, DatabaseProvider.POSTGRESQL];

    /// <summary>
    /// The <see cref="DatabaseProvider"/> argument of the running theory, SQLite for a fact: lets a class that builds
    /// its database before the test (InitializeAsync) run a few of its tests on every provider
    /// </summary>
    public static DatabaseProvider CurrentProvider =>
        (TestContext.Current.Test as IXunitTest)?.TestMethodArguments.OfType<DatabaseProvider>()
        .Select(x => (DatabaseProvider?)x).FirstOrDefault() ?? DatabaseProvider.SQLITE;

    private readonly SemaphoreSlim _lock = new(1, 1);
    private MySqlContainer? _mysql;
    private PostgreSqlContainer? _postgres;

    /// <summary>The connection string of a new, empty database (the migrations create it)</summary>
    public async Task<string> CreateAsync(DatabaseProvider provider)
    {
        if (provider == DatabaseProvider.SQLITE)
        {
            return $"Data Source={Guid.NewGuid():N}.testdb;";
        }

        string server;
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            server = provider switch
            {
                // root and the postgres superuser: each test creates its own database
                DatabaseProvider.MYSQL => (_mysql ??= await StartAsync(() => new MySqlBuilder(MYSQL_IMAGE)
                    .WithUsername("root").WithPassword("metin2").WithCommand(LoopbackContainers.MysqlNoNativeAio)
                    .OnLoopbackOnly().Build())).GetConnectionString(),
                DatabaseProvider.POSTGRESQL => (_postgres ??= await StartAsync(() => new PostgreSqlBuilder(POSTGRES_IMAGE)
                    .WithUsername("postgres").WithPassword("metin2").OnLoopbackOnly().Build())).GetConnectionString(),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
            };
        }
        finally
        {
            _lock.Release();
        }

        var builder = new DbConnectionStringBuilder { ConnectionString = server };
        builder["Database"] = $"t{Guid.NewGuid():N}";
        return builder.ConnectionString;
    }

    /// <param name="build">The builder's Build(): without a Docker endpoint it is Build() that throws (Validate)</param>
    private static async Task<T> StartAsync<T>(Func<T> build) where T : class, IContainer
    {
        T? container = null;
        try
        {
            container = build();
            await container.StartWithLogAsync(TestContext.Current.CancellationToken);
            return container;
        }
        catch (DockerUnavailableException e)
        {
            if (container is not null) await container.DisposeAsync();
            Assert.Skip($"Docker is not available, so this provider is not tested here: {e.Message}");
            throw; // unreachable: Assert.Skip throws
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_mysql is not null) await _mysql.DisposeAsync();
        if (_postgres is not null) await _postgres.DisposeAsync();
        _lock.Dispose();
    }
}
