using AwesomeAssertions;
using NSubstitute;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// The original's chat block (AFFECT_BLOCK_CHAT, a GM's punishment): no chat line, shout or whisper while it lasts,
/// with the original's PT messages; a refused whisper does not count on the PMCounter
/// </summary>
public class ChatBlockTests
{
    private static void Block(PlayerEntity player, int seconds) =>
        player.AddAffect(PlayerEntity.AFFECT_BLOCK_CHAT, EApplyType.NONE, 0, 0, seconds, 0, evenIfZero: true);

    [Theory]
    [InlineData(0, "O teu Chat está bloqueado.")]
    [InlineData(59, "Faltam 59 segundos para o bloqueio do chat acabar.")]
    [InlineData(61, "Faltam 1 minutos e 1 segundos para o teu bloqueio de chat passar.")]
    [InlineData(3605, "Faltam 1 horas e 5 segundos para o teu bloqueio de chat passar.")]
    [InlineData(3661, "Faltam 1 horas, 1 minutos e 1 segundos para o bloqueio de chat passar.")]
    public void Message_IsTheOriginals(int seconds, string message) =>
        PlayerEntity.ChatBlockMessage(seconds).Should().Be(message);

    [Fact]
    public void Blocked_UntilTheBlockEnds()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.IsChatBlocked(withTimeLeft: true).Should().BeFalse();

        Block(player, 60);
        world.Connections[0].Log = [];
        player.IsChatBlocked(withTimeLeft: true).Should().BeTrue();
        world.Connections[0].Log.Should().Equal(typeof(ChatOutcoming));

        player.RemoveAffects(PlayerEntity.AFFECT_BLOCK_CHAT); // as its expiry event does
        player.IsChatBlocked(withTimeLeft: true).Should().BeFalse("the block ended");
    }

    [Fact]
    public async Task BlockedWhispers_DoNotGoOut_NorCountOnThePmCounterAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        var player = world.Players[0];
        world.Connections[1].Log = [];
        var handler = new WhisperHandler(NullLogger<WhisperHandler>.Instance, world.Get<IItemManager>());
        Task WhisperAsync() => handler.ExecuteAsync(new GamePacketContext<WhisperIncoming>(
            new WhisperIncoming { NameTo = "1", Message = "olá" }, world.Connections[0]),
            TestContext.Current.CancellationToken);

        Block(player, 60);
        for (var i = 0; i < 10; i++) await WhisperAsync();
        world.Connections[1].Log.Should().BeEmpty("blocked");

        player.RemoveAffects(PlayerEntity.AFFECT_BLOCK_CHAT);
        for (var i = 0; i < new ChatOptions().WhispersPerBurst; i++) await WhisperAsync();
        world.Connections[0].Closed.Should().BeFalse("the blocked ones did not count");
        world.Connections[1].Log!.Count(t => t == typeof(WhisperOutcoming)).Should().Be(4);
    }

    private static SanctionData Mute(DateTime? endsAt = null) => new(Guid.NewGuid(), Guid.NewGuid(), SanctionKind.MUTE,
        "motivo", "GM", DateTime.UtcNow.AddMinutes(-1), endsAt, null, null, null);

    /// <summary>S2-50: the mute of the account holds for the whisper, not only for the chat line and the shout</summary>
    [Fact]
    public async Task AMutedAccount_CannotWhisper_UntilTheMuteIsReadAgainAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        var player = world.Players[0];
        world.Connections[0].AccountId = Guid.NewGuid();
        world.Connections[1].Log = [];
        var sanctions = Substitute.For<ISanctionService>();
        sanctions.GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Mute());
        var handler = new WhisperHandler(NullLogger<WhisperHandler>.Instance, world.Get<IItemManager>(), sanctions);
        Task WhisperAsync() => handler.ExecuteAsync(new GamePacketContext<WhisperIncoming>(
            new WhisperIncoming { NameTo = "1", Message = "olá" }, world.Connections[0]),
            TestContext.Current.CancellationToken);

        await WhisperAsync();
        world.Connections[1].Log.Should().BeEmpty("muted");

        sanctions.GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((SanctionData?)null);
        await WhisperAsync();
        world.Connections[1].Log.Should().BeEmpty("the entity still has the mute it read: it reads again when told");

        player.Mute.Invalidate(); // the message of the lift, or the check of the open sessions
        await WhisperAsync();
        world.Connections[1].Log!.Count(t => t == typeof(WhisperOutcoming)).Should().Be(1);
    }

    /// <summary>If the auth server does not answer, the last mute known stays: neither dropped nor invented</summary>
    [Fact]
    public async Task IfTheAuthServerDoesNotAnswer_TheLastMuteKnownStaysAsync()
    {
        using var world = new TickWorld(mobs: 0, players: 2);
        var player = world.Players[0];
        world.Connections[0].AccountId = Guid.NewGuid();
        world.Connections[1].Log = [];
        var sanctions = Substitute.For<ISanctionService>();
        sanctions.GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Mute());
        var handler = new WhisperHandler(NullLogger<WhisperHandler>.Instance, world.Get<IItemManager>(), sanctions);
        Task WhisperAsync() => handler.ExecuteAsync(new GamePacketContext<WhisperIncoming>(
            new WhisperIncoming { NameTo = "1", Message = "olá" }, world.Connections[0]),
            TestContext.Current.CancellationToken);
        await WhisperAsync(); // reads the mute

        sanctions.GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns<SanctionData?>(_ => throw new HttpRequestException("down"));
        player.Mute.Invalidate();
        await WhisperAsync();

        world.Connections[1].Log.Should().BeEmpty("the auth server is down and the account was muted");
        await sanctions.Received(2).GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await WhisperAsync(); // not read again at once: the chat does not wait for a server that is down
        await sanctions.Received(2).GetMuteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }
}
