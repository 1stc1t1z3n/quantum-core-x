using System.Net;
using AwesomeAssertions;
using Core.Persistence;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;
using Xunit;

namespace Game.Tests;

/// <summary>Session numbers (ADR-003) at the player entity: the warp, the logout and the write unit</summary>
public partial class ItemDropPersistenceTests
{
    private PlayerEntity EntityOfSelection(long number) => ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
        new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO }, _connection, number);

    private readonly CommitHook _commits = new();

    /// <summary>Runs something once, after the next transaction commits</summary>
    private sealed class CommitHook : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        public Func<Task>? After;

        public override async Task TransactionCommittedAsync(System.Data.Common.DbTransaction transaction,
            Microsoft.EntityFrameworkCore.Diagnostics.TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            var after = Interlocked.Exchange(ref After, null);
            if (after is not null) await after();
        }
    }

    private async Task<long> SelectAsync() =>
        await _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>().BeginSessionAsync(PLAYER_ID);

    // The warp, and the phase select, hand the character over: the next selection (here or in another core) finds it
    // written and its session is not refused; the one before it is
    [Fact]
    public async Task Warp_AndThePhaseSelect_ThenANewSelection_WriteNormallyAsync()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        var first = EntityOfSelection(await SelectAsync());
        first.Player.Gold = 111;
        first.Teleport(500, 500);
        await Warps.DoneAsync(first);
        _connection.Received(1).Send(Arg.Any<Warp>());
        (await DbGoldAsync()).Should().Be(111);

        var second = EntityOfSelection(await SelectAsync()); // the destination core selects the character
        second.Player.Gold = 222;
        await second.OnDespawnAsync(); // back to the selection (/phase_select): the logout save
        (await DbGoldAsync()).Should().Be(222);

        using var third = EntityOfSelection(await SelectAsync()); // and chooses it again
        third.Player.Gold = 333;
        await third.OnDespawnAsync();
        (await DbGoldAsync()).Should().Be(333);
        Queue.StaleRefused.Should().Be(0);
        (first.SessionNumber, second.SessionNumber, third.SessionNumber).Should().Be((1, 2, 3));
        first.Dispose();
        second.Dispose();
    }

    // The character is committed and then a later session takes it (another core selected it) before the bar is
    // written: the bar is refused for its number, and that stops the warp and closes the session, which a refused bar
    // does not do otherwise (QuickBar_DatabaseRefusesTheSave_TheSkillsAndTheCharacterAreSavedAsync)
    [Fact]
    public async Task Warp_AfterTheCharacterCommitted_ALaterSessionTakesIt_StopsTheWarpAndClosesAsync()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        using var entity = EntityOfSelection(await SelectAsync());
        entity.QuickSlotBar.Add(0, new QuickSlotData { Type = 1, Position = 3 });
        entity.Player.Gold = 444;
        var characterWritten = false;
        var update = WriteFailures.Matches("UPDATE", "Players");
        _writeFailures.When(command =>
        {
            if (update(command) && !command.CommandText.Contains("SessionNumber")) characterWritten = true;
            return false;
        });
        // after the commit of the batch that wrote the character, and before the bar's: the other core selects
        async Task OtherCoreSelectsAsync()
        {
            if (!characterWritten)
            {
                _commits.After = OtherCoreSelectsAsync;
                return;
            }

            await using var other = _services.CreateAsyncScope();
            await other.ServiceProvider.GetRequiredService<GameDbContext>().Players.Where(x => x.Id == PLAYER_ID)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber + 1));
        }

        _commits.After = OtherCoreSelectsAsync;

        entity.Teleport(500, 500);
        await Warps.DoneAsync(entity);

        _connection.DidNotReceive().Send(Arg.Any<Warp>());
        _connection.Received().Close(Arg.Any<bool>());
        characterWritten.Should().BeTrue();
        (await DbGoldAsync()).Should().Be(444, "the character was written before the other core took it");
        (await _db.PlayerQuickSlots.AsNoTracking().AnyAsync(x => x.PlayerId == PLAYER_ID, TestContext.Current.CancellationToken))
            .Should().BeFalse("the bar came from the session that was behind");
    }

    // A warp that starts inside a write unit does not join it: the unit is closed when the logout save runs, and a
    // save that joined it would never reach the queue
    [Fact]
    public async Task Teleport_InsideAWriteUnit_TheLogoutSaveIsQueuedAsync()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        _player.Player.Gold = 777;
        using (_player.BeginWriteUnit())
        {
            _player.Teleport(500, 500);
        }

        await Warps.DoneAsync(_player);

        _connection.Received(1).Send(Arg.Any<Warp>());
        (await DbGoldAsync()).Should().Be(777);
    }
}
