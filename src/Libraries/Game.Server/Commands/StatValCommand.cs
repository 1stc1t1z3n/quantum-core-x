using CommandLine;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Commands;

// Client sends "/stat_val st|ht|dx|iq [count]" from the character window + button.
// Normal click: count=1. Ctrl+click: count=10.
// Like the original (S2-06): only st/ht/dx/iq, up to 90 each, any count above 0 (limited by the points left and by 90),
// and never while transformed.
[Command("stat_val", "Adds status points via client stat name (st/ht/dx/iq)")]
[Command("stat", "Adds a status point (st/ht/dx/iq)")]
[CommandNoPermission]
public class StatValCommand : ICommandHandler<StatValCommandOptions>
{
    internal const uint StatMax = 90;
    internal const string PolymorphedMessage = "You can not change your status while transformed";

    internal static readonly Dictionary<string, EPoint> StatMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["st"] = EPoint.ST,
        ["ht"] = EPoint.HT,
        ["dx"] = EPoint.DX,
        ["iq"] = EPoint.IQ,
    };

    public Task ExecuteAsync(CommandContext<StatValCommandOptions> context)
    {
        if (!StatMap.TryGetValue(context.Arguments.StatName, out var point) || context.Arguments.Count <= 0)
            return Task.CompletedTask;

        if (context.Player is PlayerEntity { IsPolymorphed: true })
        {
            context.Player.SendChatInfo(PolymorphedMessage);
            return Task.CompletedTask;
        }

        // GetPoint returns uint: casting to int turns values above int.MaxValue negative
        var available = context.Player.GetPoint(EPoint.STATUS_POINTS);
        if (available == 0)
            return Task.CompletedTask;

        var current = context.Player.GetPoint(point);
        if (current >= StatMax)
            return Task.CompletedTask;

        var count = Math.Min((uint)context.Arguments.Count, available);
        count = Math.Min(count, StatMax - current);

        context.Player.AddPoint(point, (int)count);
        context.Player.AddPoint(EPoint.STATUS_POINTS, -(int)count);
        context.Player.SendPoints();
        return Task.CompletedTask;
    }
}

public class StatValCommandOptions
{
    [Value(0)] public string StatName { get; set; } = "";
    [Value(1)] public int Count { get; set; } = 1;
}
