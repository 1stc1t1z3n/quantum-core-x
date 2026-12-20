using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets.Quest;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class QuestAnswerHandler : IGamePacketHandler<QuestAnswer>
{
    private readonly ILogger<QuestAnswerHandler> _logger;

    // ponytail: one warning per 10 s for the whole server; per connection if one client's spam hides another's
    private static long _lastWarningAt = -10_000;

    public QuestAnswerHandler(ILogger<QuestAnswerHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<QuestAnswer> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        var answer = ctx.Packet.Answer;
        if (player.CurrentQuest?.Answer(answer) ?? false)
        {
            _logger.LogDebug("Quest answer: {Answer}", answer);
            return Task.CompletedTask;
        }

        // Not offered, or nothing waits for it (stale or forged): ignore it, like a closed dialog
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastWarningAt);
        if (now - last >= 10_000 && Interlocked.CompareExchange(ref _lastWarningAt, now, last) == last)
        {
            _logger.LogWarning("Ignored quest answer {Answer} from {Name}: no such option is waiting", answer,
                player.Name);
        }

        return Task.CompletedTask;
    }
}
