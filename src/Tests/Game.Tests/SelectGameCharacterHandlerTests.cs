using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Select;

namespace Game.Tests;

/// <summary>Character select takes the next session number before it reads the character, and passes it to the entity</summary>
public class SelectGameCharacterHandlerTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private readonly IPlayerManager _players = Substitute.For<IPlayerManager>();
    private readonly IPlayerFactory _factory = Substitute.For<IPlayerFactory>();
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly SelectGameCharacterHandler _handler;

    public SelectGameCharacterHandlerTests()
    {
        _connection.AccountId.Returns(Account);
        _world.GetPlayerByPid(Arg.Any<uint>()).Returns((IPlayerEntity?)null); // nobody of this core has it
        _handler = new SelectGameCharacterHandler(NullLogger<SelectGameCharacterHandler>.Instance, _players, _factory,
            _world);
    }

    [Fact]
    public async Task TheNumberIsRaisedBeforeTheCharacterIsRead_AndGoesToTheEntityAsync()
    {
        var found = new PlayerData { Id = 9, Name = "Found", Gold = 1 };
        var read = new PlayerData { Id = 9, Name = "Found", Gold = 2 }; // what the database has after the number
        _players.GetPlayerAsync(Account, 2).Returns(found, read);
        _players.BeginSessionAsync(9).Returns(7L);
        var entity = Substitute.For<IPlayerEntity>();
        entity.Player.Returns(read);
        entity.Connection.Returns(_connection);
        _factory.CreatePlayerAsync(_connection, read, 7).Returns(entity);

        await _handler.ExecuteAsync(new GamePacketContext<SelectCharacter>(new SelectCharacter { Slot = 2 }, _connection),
            TestContext.Current.CancellationToken);

#pragma warning disable VSTHRD110 // a recorded call, not awaited
        Received.InOrder(() =>
        {
            _players.GetPlayerAsync(Account, 2); // finds the character
            _players.BeginSessionAsync(9);
            _players.GetPlayerAsync(Account, 2); // reads it, after the number
            _factory.CreatePlayerAsync(_connection, read, 7);
        });
#pragma warning restore VSTHRD110
    }

    [Fact]
    public async Task ACharacterThatIsInTheWorldOfThisCore_IsNotSelectedAgain_ItsSessionKeepsTheNumberAsync()
    {
        _players.GetPlayerAsync(Account, 2).Returns(new PlayerData { Id = 9, Name = "Found" });
        _world.GetPlayerByPid(9).Returns(Substitute.For<IPlayerEntity>());

        await _handler.ExecuteAsync(new GamePacketContext<SelectCharacter>(new SelectCharacter { Slot = 2 }, _connection),
            TestContext.Current.CancellationToken);

        await _players.DidNotReceive().BeginSessionAsync(Arg.Any<uint>());
        await _factory.DidNotReceive().CreatePlayerAsync(Arg.Any<IGameConnection>(), Arg.Any<PlayerData>(), Arg.Any<long>());
        _connection.Received().Close(Arg.Any<bool>());
    }

    // Two connections of one account select the same character: the one that asks later waits for the one that is
    // still in the database, so its number is the later one (and it is the session that stays)
    [Fact]
    public async Task TwoSelectionsOfOneCharacter_TakeTheirNumbersOneAfterTheOtherAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var character = new PlayerData { Id = 9, Name = "Found" };
        _players.GetPlayerAsync(Account, 2).Returns(character);
        var firstNumber = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        #pragma warning disable VSTHRD003 // a task the test completes itself
        _players.BeginSessionAsync(9).Returns(_ =>
        {
            asked.TrySetResult();
            return firstNumber.Task;
        }, _ => Task.FromResult(8L));
#pragma warning restore VSTHRD003
        var second = Substitute.For<IGameConnection>();
        second.AccountId.Returns(Account);
        var firstEntity = Substitute.For<IPlayerEntity>();
        firstEntity.Connection.Returns(_connection);
        firstEntity.Player.Returns(character);
        var secondEntity = Substitute.For<IPlayerEntity>();
        secondEntity.Connection.Returns(second);
        secondEntity.Player.Returns(character);
        _factory.CreatePlayerAsync(_connection, character, 7).Returns(firstEntity);
        _factory.CreatePlayerAsync(second, character, 8).Returns(secondEntity);

        var packet = new SelectCharacter { Slot = 2 };
        var first = _handler.ExecuteAsync(new GamePacketContext<SelectCharacter>(packet, _connection), ct);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        var later = _handler.ExecuteAsync(new GamePacketContext<SelectCharacter>(packet, second), ct);
        await Task.WhenAny(later, Task.Delay(300, ct)); // it must not get to the database while the first is there

        _players.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "BeginSessionAsync").Should().Be(1);

        firstNumber.SetResult(7);
        await first;
        await later;

#pragma warning disable VSTHRD110 // a recorded call, not awaited
        Received.InOrder(() =>
        {
            _factory.CreatePlayerAsync(_connection, character, 7);
            _factory.CreatePlayerAsync(second, character, 8);
        });
#pragma warning restore VSTHRD110
    }
}
