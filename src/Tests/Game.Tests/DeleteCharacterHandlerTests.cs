using System.Net;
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
public sealed class DeleteCharacterHandlerTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private readonly IPlayerManager _players = Substitute.For<IPlayerManager>();
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IDeleteCodeChecker _codes = Substitute.For<IDeleteCodeChecker>();
    private readonly DeleteCharacterHandler _handler;

    public DeleteCharacterHandlerTests()
    {
        _connection.AccountId.Returns(Account);
        _players.GetPlayerAsync(Account, 0).Returns(new PlayerData { Id = 9, Name = "Alvo" });
        // the account's code is "1234567"; the packet is read up to its terminator
        _codes.MatchesAsync(Account, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(x => x.ArgAt<string>(1) == "1234567");
        _handler = new DeleteCharacterHandler(NullLogger<DeleteCharacterHandler>.Instance, _players, _codes);
    }

    private Task SendAsync(string code) => _handler.ExecuteAsync(
        new GamePacketContext<DeleteCharacter>(new DeleteCharacter { Slot = 0, Code = code }, _connection),
        TestContext.Current.CancellationToken);

    [Fact]
    public async Task ACharacterThatIsInPlay_IsRefusedWithOneFailAsync()
    {
        _players.DeletePlayerAsync(Arg.Any<PlayerData>()).Returns(false);

        await SendAsync("1234567");

        _connection.Received(1).Send(Arg.Any<DeleteCharacterFail>());
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterSuccess>());
    }

    [Fact]
    public async Task AWrongCode_IsRefusedWithOneFail_AndDeletesNothingAsync()
    {
        await SendAsync("0000000");

        _connection.Received(1).Send(Arg.Any<DeleteCharacterFail>());
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterSuccess>());
        await _players.DidNotReceive().DeletePlayerAsync(Arg.Any<PlayerData>());
    }

    [Fact]
    public async Task ADeletedCharacter_GetsOneSuccessAsync()
    {
        _players.DeletePlayerAsync(Arg.Any<PlayerData>()).Returns(true);

        await SendAsync("1234567");

        _connection.Received(1).Send(Arg.Is<DeleteCharacterSuccess>(x => x.Slot == 0));
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterFail>());
    }

    [Fact]
    public async Task WithoutTheAuthServer_NothingIsDeleted_AndTheClientGetsOneFailAsync()
    {
        _codes.MatchesAsync(Account, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<bool>>(_ => throw new HttpRequestException("down"));

        await SendAsync("1234567");

        _connection.Received(1).Send(Arg.Any<DeleteCharacterFail>());
        _connection.DidNotReceive().Send(Arg.Any<DeleteCharacterSuccess>());
        await _players.DidNotReceive().DeletePlayerAsync(Arg.Any<PlayerData>());
    }
}
