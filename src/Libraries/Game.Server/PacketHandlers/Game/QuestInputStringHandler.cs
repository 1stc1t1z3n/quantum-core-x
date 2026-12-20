using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// The text typed in a quest's text box (CG 30), as the original's QuestInputString: given to the dialog that
/// waits for it, ignored otherwise (the original logs "not wait for a input")
/// </summary>
public class QuestInputStringHandler : IGamePacketHandler<QuestInputString>
{
    private readonly ILogger<QuestInputStringHandler> _logger;

    // ponytail: one warning per 10 s for the whole server, as QuestAnswerHandler
    private static long _lastWarningAt = -10_000;

    public QuestInputStringHandler(ILogger<QuestInputStringHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<QuestInputString> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        // the text is the player's: only its length is logged
        if (player.CurrentQuest is Quest.Quest quest && quest.Input(ctx.Packet.Message))
        {
            _logger.LogDebug("Quest input of {Length} characters", ctx.Packet.Message.Length);
            return Task.CompletedTask;
        }

        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastWarningAt);
        if (now - last >= 10_000 && Interlocked.CompareExchange(ref _lastWarningAt, now, last) == last)
        {
            _logger.LogWarning("Ignored quest input from {Name}: no text box is waiting", player.Name);
        }

        return Task.CompletedTask;
    }
}
