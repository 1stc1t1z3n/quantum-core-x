using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Select;

namespace Game.Tests;

/// <summary>Deleting a character: the client gets one answer, a success only for a character that was deleted</summary>
public sealed class DeleteCharacterHandlerTests : IDisposable
{
    private static readonly Guid Account = Guid.NewGuid();
    private readonly IPlayerManager _players = Substitute.For<IPlayerManager>();
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly HttpClient _http = new(new AccountHandler()) { BaseAddress = new Uri("http://auth.test") };
    private readonly DeleteCharacterHandler _handler;

    public DeleteCharacterHandlerTests()
    {
        _connection.AccountId.Returns(Account);
        _players.GetPlayerAsync(Account, 0).Returns(new PlayerData { Id = 9, Name = "Alvo" });
        _handler = new DeleteCharacterHandler(NullLogger<DeleteCharacterHandler>.Instance, _players, _http);
    }

    public void Dispose() => _http.Dispose();

    // the account's code is "1234567"; the packet carries it with one more character
    private Task SendAsync(string code) => _handler.ExecuteAsync(
        new GamePacketContext<DeleteCharacter>(new DeleteCharacter { Slot = 0, Code = code }, _connection),
        TestContext.Current.CancellationToken);

    [Fact]
    public async Task ACharacterThatIsInPlay_IsRefusedWithOneFailAsync()
    {
        _players.DeletePlayerAsync(Arg.Any<PlayerData>()).Returns(false);

        await SendAsync("12345678");

        _connection.Received(1).Send(Arg.Any<DeleteCharacterFail>());
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterSuccess>());
    }

    [Fact]
    public async Task AWrongCode_IsRefusedWithOneFail_AndDeletesNothingAsync()
    {
        await SendAsync("00000000");

        _connection.Received(1).Send(Arg.Any<DeleteCharacterFail>());
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterSuccess>());
        await _players.DidNotReceive().DeletePlayerAsync(Arg.Any<PlayerData>());
    }

    [Fact]
    public async Task ADeletedCharacter_GetsOneSuccessAsync()
    {
        _players.DeletePlayerAsync(Arg.Any<PlayerData>()).Returns(true);

        await SendAsync("12345678");

        _connection.Received(1).Send(Arg.Is<DeleteCharacterSuccess>(x => x.Slot == 0));
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterFail>());
    }

    private sealed class AccountHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new AccountData { Id = Account, DeleteCode = "1234567" })
            });
    }
}
