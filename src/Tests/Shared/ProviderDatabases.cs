using System.Data.Common;
using Core.Persistence;
using DotNet.Testcontainers.Containers;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;

[assembly: Xunit.AssemblyFixture(typeof(QuantumCore.Tests.ProviderDatabases))]

namespace QuantumCore.Tests;

/// <summary>
/// One MySQL and one PostgreSQL container for the whole test assembly (Testcontainers, same images as the
/// MigrateTests), started on first use so the SQLite-only tests do not need Docker. Each call gives a new empty
/// database; the test's MigrateAsync creates it.
/// </summary>
public sealed class ProviderDatabases : IAsyncDisposable
{
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:9.7.2")
        .WithUsername("root") // root: the tests create one database each
        .WithPassword("metin2")
        .Build();

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18.4-alpine3.24")
        .WithUsername("metin2")
        .WithPassword("metin2")
        .Build();

    private readonly Lazy<Task> _mysqlStarted;
    private readonly Lazy<Task> _postgresStarted;

    public ProviderDatabases()
    {
        _mysqlStarted = new Lazy<Task>(() => _mysql.StartAsync());
        _postgresStarted = new Lazy<Task>(() => _postgres.StartAsync());
    }

    public async Task<string> NewDatabaseAsync(DatabaseProvider provider)
    {
        var name = $"t{Guid.NewGuid():N}";
        if (provider == DatabaseProvider.SQLITE)
        {
            return $"Data Source={name}.testdb;";
        }

        IDatabaseContainer container = provider == DatabaseProvider.MYSQL ? _mysql : _postgres;
        await (provider == DatabaseProvider.MYSQL ? _mysqlStarted : _postgresStarted).Value;
        var builder = new DbConnectionStringBuilder { ConnectionString = container.GetConnectionString() };
        builder["Database"] = name;
        return builder.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        await _mysql.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}
