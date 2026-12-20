using System.Net;
using Auth.Tests.Extensions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Auth.PacketHandlers;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Auth.Persistence.Extensions;
using QuantumCore.Caching;
using QuantumCore.Tests;
using Xunit;

namespace Auth.Tests;

/// <summary>S1-30: the account admin/admin seeded by the migrations cannot log in outside Development.</summary>
public class SeedAccountTests(ProviderDatabases databases)
{
    [Theory]
    [InlineData(DatabaseProvider.SQLITE, "Production", 1)]
    [InlineData(DatabaseProvider.SQLITE, "Staging", 1)]
    [InlineData(DatabaseProvider.SQLITE, "Development", 0)]
    [InlineData(DatabaseProvider.MYSQL, "Production", 1)]
    [InlineData(DatabaseProvider.MYSQL, "Development", 0)]
    [InlineData(DatabaseProvider.POSTGRESQL, "Production", 1)]
    [InlineData(DatabaseProvider.POSTGRESQL, "Development", 0)]
    public async Task LockSeedAccountOutsideDevelopment_AdminAdminLoginAsync(DatabaseProvider provider,
        string environment, int changed)
    {
        var connectionString = await databases.NewDatabaseAsync(provider);
        var ct = TestContext.Current.CancellationToken;
        var hostEnvironment = Substitute.For<IHostEnvironment>();
        hostEnvironment.EnvironmentName.Returns(environment);
        using var log = new PacketLogRedactionTests.ListLoggerProvider();
        await using var services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddLogging(b => b.AddProvider(log))
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddAuthDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_AUTH, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = provider;
            })
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await db.Database.MigrateAsync(ct);
        Assert.True(await LoginAsync(scope.ServiceProvider), "the migrations seed admin/admin");

        log.Messages.Clear(); // the migrations log the seed INSERT
        Assert.Equal(changed, await db.LockSeedAccountOutsideDevelopmentAsync(hostEnvironment, ct));
        Assert.Equal(0, await db.LockSeedAccountOutsideDevelopmentAsync(hostEnvironment, ct)); // idempotent

        Assert.Equal(changed == 0, await LoginAsync(scope.ServiceProvider));
        Assert.True(await db.Accounts.AnyAsync(x => x.Id == Account.SeedAccountId, ct), "the row is kept");
        Assert.Equal(changed > 0, log.Messages.Any(m => m.Contains("UPDATE", StringComparison.Ordinal)));
        Assert.DoesNotContain(log.Messages, m => m.Contains("$2", StringComparison.Ordinal)); // no bcrypt hash
    }

    /// <summary>Real LoginRequestHandler and AccountRepository on the test database, admin/admin</summary>
    private static async Task<bool> LoginAsync(IServiceProvider services)
    {
        var connection = Substitute.For<IAuthConnection>();
        connection.RemoteIpAddress.Returns(IPAddress.Loopback);
        var handler = new LoginRequestHandler(services.GetRequiredService<IAccountRepository>(),
            NullLogger<LoginRequestHandler>.Instance, Substitute.For<ICacheManager>());

        await handler.ExecuteAsync(
            new AuthPacketContext<LoginRequest>(new LoginRequest { Username = "admin", Password = "admin" },
                connection), TestContext.Current.CancellationToken);

        var success = connection.ReceivedCalls().Any(c => c.GetArguments().SingleOrDefault() is LoginSuccess);
        if (!success)
        {
            connection.Received(1).Send(Arg.Is<LoginFailed>(p => p.Status == "WRONGPWD"));
        }

        return success;
    }
}
