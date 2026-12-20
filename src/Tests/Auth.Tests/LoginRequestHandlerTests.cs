using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.Auth.PacketHandlers;
using QuantumCore.Auth.Packets;
using QuantumCore.Caching.InMemory;
using Xunit;

namespace Auth.Tests;

public class LoginRequestHandlerTests
{
    private const string USERNAME = "repetido";
    private const string PASSWORD = "Segredo-123";
    private static readonly Guid AccountId = Guid.Parse("4d7c5f61-2a3b-4f0e-9c1d-6e8a7b9c0d12");
    private static readonly string AccountTokenKey = $"account:token:{AccountId}";

    private readonly InMemoryRedisStore _shared = new();
    private readonly ICacheManager _cache = Substitute.For<ICacheManager>();
    private readonly LoginRequestHandler _handler;

    public LoginRequestHandlerTests()
    {
        _cache.Shared.Returns(_shared);
        _cache.Server.Returns(new InMemoryRedisStore());
        var accounts = Substitute.For<IAccountRepository>();
        accounts.FindByNameAsync(USERNAME).Returns(new AccountData
        {
            Id = AccountId, Username = USERNAME, Password = BCrypt.Net.BCrypt.HashPassword(PASSWORD, 4),
            AccountStatus = new AccountStatusData { AllowLogin = true },
        });
        _handler = new LoginRequestHandler(accounts, NullLogger<LoginRequestHandler>.Instance, _cache);
    }

    // A second login drops the session in the game, but its core deletes the account key only after the logout
    // save. The auth deleted the key itself and let the new login in at once: it loaded the database before that
    // save, or while the old session was still in the game on another core (a rollback or a dupe).
    [Fact]
    public async Task AlreadyLoggedIn_TheDropKeepsRefusing_UntilTheOldSessionEndsAsync()
    {
        await _shared.SetAsync(AccountTokenKey, 1234u); // the session in the game

        (await LoginAsync()).Should().Be("ALREADY");
        (await LoginAsync()).Should().Be("ALREADY", "the old session has not saved and ended yet");
        await _cache.Received(1).PublishAsync("account:drop-connection", AccountId);
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(1);

        await _shared.DelAsync(AccountTokenKey); // GameConnection.EndSessionAsync, after the logout save

        (await LoginAsync()).Should().BeNull("the next login gets in");
    }

    /// <summary>The status of the LoginFailed sent, or null for a LoginSuccess</summary>
    private async Task<string?> LoginAsync()
    {
        var connection = Substitute.For<IAuthConnection>();
        connection.RemoteIpAddress.Returns(IPAddress.Loopback);
        await _handler.ExecuteAsync(new AuthPacketContext<LoginRequest>(
            new LoginRequest { Username = USERNAME, Password = PASSWORD }, connection),
            TestContext.Current.CancellationToken);
        var sent = connection.ReceivedCalls().SelectMany(c => c.GetArguments()).ToArray();
        if (sent.OfType<LoginSuccess>().Any()) return null;
        return sent.OfType<LoginFailed>().Single().Status;
    }
}
