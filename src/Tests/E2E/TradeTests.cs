using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Exchange;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>The trade window (docs/design/trades.md) with two bots</summary>
public sealed class TradeTests(TestServer server) : IClassFixture<TestServer>
{
    private static readonly TimeSpan Timeout = HeadlessClient.DefaultTimeout;

    private async Task<(HeadlessClient Bot, IPlayerEntity Player)> EnterAsync(string name, CancellationToken ct)
    {
        var (bot, _) = await server.EnterGameAsync(name.ToLowerInvariant(), name, ct);
        return (bot, server.Player(name));
    }

    private static async Task OpenAsync(HeadlessClient a, IPlayerEntity pa, HeadlessClient b, IPlayerEntity pb,
        CancellationToken ct)
    {
        await a.WaitForAsync<SpawnCharacter>(s => s.Vid == pb.Vid, Timeout, ct);
        await b.WaitForAsync<SpawnCharacter>(s => s.Vid == pa.Vid, Timeout, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.Start, Arg1 = pb.Vid }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Start && r.Arg1 == pb.Vid, Timeout, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Start && r.Arg1 == pa.Vid, Timeout, ct);
    }

    [Fact]
    public async Task ItemsAndYang_BothWays_AreThereAfterLoggingBackInAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (a, pa) = await EnterAsync("Troca1", ct);
        var (b, pb) = await EnterAsync("Troca2", ct);
        await server.OnTheTickAsync(() =>
        {
            pa.SetPoint(EPoint.GOLD, 1_000);
            pb.SetPoint(EPoint.GOLD, 400);
        });
        await server.GiveItemAsync(pa, TestServer.Sword);
        var sword = await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);
        await server.GiveItemAsync(pb, TestServer.AddBonus);
        var bonus = await b.WaitForAsync<SetItem>(i => i.ItemId == TestServer.AddBonus, Timeout, ct);
        await OpenAsync(a, pa, b, pb, ct);

        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 0, Window = sword.Window, Cell = sword.Position }, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemAdd && r.IsMe == 0 && r.Arg1 == TestServer.Sword, Timeout, ct);
        await b.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 5, Window = bonus.Window, Cell = bonus.Position }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemAdd && r.IsMe == 0 && r.Arg1 == TestServer.AddBonus, Timeout, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.GoldAdd, Arg1 = 300 }, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.GoldAdd && r.IsMe == 0 && r.Arg1 == 300, Timeout, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.Accept }, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Accept && r.Arg1 == 1, Timeout, ct);
        await b.SendAsync(new ExchangeRequest { Action = ExchangeAction.Accept }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        await b.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);
        await a.SyncAsync(ct);

        pa.Inventory.Items.Select(x => x.ItemId).Should().Equal(TestServer.AddBonus);
        pb.Inventory.Items.Select(x => x.ItemId).Should().Equal(TestServer.Sword);
        (pa.GetPoint(EPoint.GOLD), pb.GetPoint(EPoint.GOLD)).Should().Be((700u, 700u));

        // what the database has: both log out and back in
        await a.DisposeAsync();
        await b.DisposeAsync();
        await TestServer.WaitUntilAsync(() => Task.FromResult(server.World.GetPlayer("Troca1") is null &&
                                                              server.World.GetPlayer("Troca2") is null),
            "both left the world", ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        var (a2, pa2) = await EnterAsync("Troca1", ct);
        await using var _ = a2;
        var (b2, pb2) = await EnterAsync("Troca2", ct);
        await using var __ = b2;
        pa2.Inventory.Items.Select(x => x.ItemId).Should().Equal(TestServer.AddBonus);
        pb2.Inventory.Items.Select(x => x.ItemId).Should().Equal(TestServer.Sword);
        (pa2.GetPoint(EPoint.GOLD), pb2.GetPoint(EPoint.GOLD)).Should().Be((700u, 700u));
    }

    [Fact]
    public async Task TooFarApart_TheTradeEnds_NothingMovesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (a, pa) = await EnterAsync("Troca3", ct);
        await using var _ = a;
        var (b, pb) = await EnterAsync("Troca4", ct);
        await using var __ = b;
        await server.GiveItemAsync(pa, TestServer.Sword);
        var sword = await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);
        await OpenAsync(a, pa, b, pb, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 0, Window = sword.Window, Cell = sword.Position }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemAdd && r.IsMe == 1, Timeout, ct);

        await server.OnTheTickAsync(() => ((QuantumCore.Game.World.Entities.PlayerEntity)pb).PositionX += 1_000);

        await a.WaitForAsync<ChatOutcoming>(c => c.Message == "A troca foi cancelada: estão demasiado afastados.", Timeout, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        await b.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        pa.Inventory.Items.Should().ContainSingle(i => i.ItemId == TestServer.Sword);
        pb.Inventory.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task TheOtherLeaves_TheTradeEnds_AndTheItemStaysAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (a, pa) = await EnterAsync("Troca5", ct);
        await using var _ = a;
        var (b, pb) = await EnterAsync("Troca6", ct);
        await server.GiveItemAsync(pa, TestServer.Sword);
        var sword = await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, Timeout, ct);
        await OpenAsync(a, pa, b, pb, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 0, Window = sword.Window, Cell = sword.Position }, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.Accept }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.Accept && r.IsMe == 1, Timeout, ct);

        await b.DisposeAsync(); // the connection closes

        await a.WaitForAsync<ChatOutcoming>(c => c.Message == "A troca foi cancelada: Troca6 saiu.", Timeout, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.End, Timeout, ct);
        pa.Inventory.Items.Should().ContainSingle(i => i.ItemId == TestServer.Sword);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
    }

    [Fact]
    public async Task AnItemInTheWindow_CannotBeUsedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (a, pa) = await EnterAsync("Troca7", ct);
        await using var _ = a;
        var (b, pb) = await EnterAsync("Troca8", ct);
        await using var __ = b;
        await server.GiveItemAsync(pa, TestServer.SpeedPotion);
        var potion = await a.WaitForAsync<SetItem>(i => i.ItemId == TestServer.SpeedPotion, Timeout, ct);
        await OpenAsync(a, pa, b, pb, ct);
        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemAdd, Slot = 0, Window = potion.Window, Cell = potion.Position }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemAdd && r.IsMe == 1, Timeout, ct);

        await a.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);
        await a.SyncAsync(ct);
        pa.Inventory.Items.Should().ContainSingle(i => i.ItemId == TestServer.SpeedPotion, "it is in the window");

        await a.SendAsync(new ExchangeRequest { Action = ExchangeAction.ItemDel, Arg1 = 0 }, ct);
        await a.WaitForAsync<ExchangeReply>(r => r.Event == ExchangeEvent.ItemDel && r.IsMe == 1, Timeout, ct);
        await a.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(pa.Inventory.Items.All(i => i.ItemId != TestServer.SpeedPotion)),
            "the potion is used up once it is out of the window", ct);
    }
}
