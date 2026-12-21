using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>A character that was selected and never entered the game is freed when its connection closes</summary>
public sealed class DeleteCharacterTests(TestServer server) : IClassFixture<TestServer>
{
    private async Task<bool> ExistsAsync(uint id, CancellationToken ct)
    {
        using var scope = server.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.AsNoTracking()
            .AnyAsync(x => x.Id == id, ct);
    }

    /// <summary>Creates the character and selects it, so it is in LOADING; the connection then closes without entering</summary>
    private async Task<uint> CreateAndLeaveInLoadingAsync(string username, string name, CancellationToken ct)
    {
        await server.CreateAccountAsync(username);
        await using var loading = await HeadlessClient.ConnectAsync(server.Auth, server.Game, username,
            TestServer.Password, cancellationToken: ct);
        var id = (await loading.CreateOrSelectCharacterAsync(name, EPlayerClassGendered.SURA_MALE, ct)).Id;
        await SingleSessionTests.WaitUntilCreatedAsync(server, id, ct); // LOADING comes before the entity
        return id;
    }

    // The connection that selected the character closes while it is loading: the entity of the selection is freed, so
    // the character can be deleted
    [Fact]
    public async Task ACharacterSelectedAndNeverEntered_CanBeDeletedAfterTheConnectionClosesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = await CreateAndLeaveInLoadingAsync("apaga2", "Apaga2", ct);
        // a login of the account waits for the close of its other connections
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "apaga2", TestServer.Password,
            cancellationToken: ct);

        using var scope = server.Services.CreateScope();
        var players = scope.ServiceProvider.GetRequiredService<IPlayerManager>();
        var character = new PlayerData { Id = id, Name = "Apaga2" };
        (await players.DeletePlayerAsync(character)).Should().BeTrue();
        (await ExistsAsync(id, ct)).Should().BeFalse();
    }

    private async Task<(HeadlessClient Bot, byte Slot)> AccountWithACharacterInSelectAsync(string username, string name,
        CancellationToken ct)
    {
        await server.CreateAccountAsync(username);
        var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, username, TestServer.Password,
            cancellationToken: ct);
        await bot.SendAsync(new QuantumCore.API.Packets.Empire { EmpireId = (QuantumCore.API.Game.Types.EEmpire)1 }, ct);
        await bot.SendAsync(new QuantumCore.API.Packets.CreateCharacter
        {
            Slot = 0, Name = name, Class = EPlayerClassGendered.SURA_MALE,
        }, ct);
        await bot.WaitForAsync<QuantumCore.API.Packets.CreateCharacterSuccess>(null, HeadlessClient.DefaultTimeout, ct);
        return (bot, 0);
    }

    // the account service answers in process in Single; the code of the test accounts is 1234567
    [Fact]
    public async Task AWrongCode_IsRefused_AndTheRightOneDeletesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, slot) = await AccountWithACharacterInSelectAsync("apagacod", "ApagaCod", ct);
        await using var _ = bot;
        await bot.SendAsync(new QuantumCore.API.Packets.DeleteCharacter { Slot = slot, Code = "0000000" }, ct);
        await bot.WaitForAsync<QuantumCore.API.Packets.DeleteCharacterFail>(null, HeadlessClient.DefaultTimeout, ct);
        bot.PacketLog.Should().NotContain(e => e.Packet is QuantumCore.API.Packets.DeleteCharacterSuccess);

        await bot.SendAsync(new QuantumCore.API.Packets.DeleteCharacter { Slot = slot, Code = "1234567" }, ct);
        var success = await bot.WaitForAsync<QuantumCore.API.Packets.DeleteCharacterSuccess>(null, HeadlessClient.DefaultTimeout, ct);
        success.Slot.Should().Be(slot);
    }
}
