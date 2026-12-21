using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Exchange;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>The movement log (docs/design/historico-de-itens.md) read back after a real session with two bots</summary>
public sealed class ItemHistoryTests(TestServer server) : IClassFixture<TestServer>
{
    private static readonly TimeSpan Timeout = HeadlessClient.DefaultTimeout;

    /// <summary>One bot drops a sword, the other picks it up and trades it back: the trail of the item says all of it</summary>
    [Fact]
    public async Task DroppedPickedUpByAnotherAndTraded_TheTrailTellsItAllAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (a, character) = await server.EnterGameAsync("historia1", "Historia1", ct);
        await using var _ = a;
        var (b, other) = await server.EnterGameAsync("historia2", "Historia2", ct);
        await using var __ = b;
        var pa = server.Player("Historia1");
        var pb = server.Player("Historia2");
        var given = await server.GiveItemAsync(pa, TestServer.Sword);
        var slot = await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);

        await a.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Count = slot.Count }, ct);
        var ground = await b.WaitForAsync<GroundItemAdd>(g => g.ItemId == TestServer.Sword, Timeout, ct);
        await b.SendAsync(new ItemPickup { Vid = ground.Vid }, ct);
        var picked = await b.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);
        pb.GetItem(picked.Window, picked.Position)!.Id.Should().Be(given.Id, "the item keeps its id on the ground");

        await a.WaitForAsync<SpawnCharacter>(s => s.Vid == pb.Vid, Timeout, ct);
        await b.SendAsync(new ExchangeRequest { Action = ExchangeAction.Start, Arg1 = pa.Vid }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Start, Timeout, ct);
        await b.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 0, Window = picked.Window, Cell = picked.Position }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemAdd && r.IsMe == 0, Timeout, ct);
        await b.SendAsync(new ExchangeRequest { Action = ExchangeAction.Accept }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Accept && r.Arg1 == 1, Timeout, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.Accept }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);

        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        using var scope = server.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<IMovementRepository>();
        var trail = await log.GetItemTrailAsync(given.Id, token: ct);

        trail.Select(x => (x.Reason, x.FromPlayerId, x.ToPlayerId)).Should().Equal(
            ((short)MoveReason.GmCommand, (uint?)null, (uint?)character.Id),
            ((short)MoveReason.Dropped, (uint?)character.Id, (uint?)null),
            ((short)MoveReason.PickedUp, (uint?)null, (uint?)other.Id),
            ((short)MoveReason.Trade, (uint?)other.Id, (uint?)character.Id));
        var (items, _) = await log.GetOperationAsync(trail[^1].OperationId, ct);
        items.Should().ContainSingle().Which.ItemId.Should().Be(given.Id);
        trail[^1].OperationId.Should().NotBe(Guid.Empty);
        var from = DateTime.UtcNow.AddHours(-1);
        (await log.GetPlayerItemMovementsAsync(other.Id, from, DateTime.UtcNow.AddHours(1), token: ct))
            .Select(x => x.ItemId).Should().Contain(given.Id);
    }
}
