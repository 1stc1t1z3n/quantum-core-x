using CommandLine;
using QuantumCore.API;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Commands;

// Client sends "/stat- st|ht|dx|iq" from the character window - button, shown while the reset count is above 0.
// Like the original (S2-06): never while transformed, one reset per point, never below the job's start value; the
// point goes back to the status points.
[Command("stat-", "Takes a status point back (st/ht/dx/iq), using one stat reset")]
[CommandNoPermission]
public class StatMinusCommand : ICommandHandler<StatMinusCommandOptions>
{
    private readonly IJobManager _jobManager;

    public StatMinusCommand(IJobManager jobManager)
    {
        _jobManager = jobManager;
    }

    public Task ExecuteAsync(CommandContext<StatMinusCommandOptions> context)
    {
        var player = context.Player;
        if (!StatValCommand.StatMap.TryGetValue(context.Arguments.StatName, out var point))
            return Task.CompletedTask;

        if (player is PlayerEntity { IsPolymorphed: true })
        {
            player.SendChatInfo(StatValCommand.PolymorphedMessage);
            return Task.CompletedTask;
        }

        if (player.GetPoint(EPoint.STAT_RESET_COUNT) == 0)
            return Task.CompletedTask;

        var job = _jobManager.Get(player.Player.PlayerClass);
        if (job is null)
            return Task.CompletedTask;

        var start = point switch
        {
            EPoint.ST => job.St,
            EPoint.HT => job.Ht,
            EPoint.DX => job.Dx,
            _ => job.Iq,
        };
        if (player.GetPoint(point) <= start)
            return Task.CompletedTask;

        player.AddPoint(point, -1); // HT and IQ recalculate max HP/SP
        player.AddPoint(EPoint.STATUS_POINTS, 1);
        player.AddPoint(EPoint.STAT_RESET_COUNT, -1);
        player.SendPoints();
        return Task.CompletedTask;
    }
}

public class StatMinusCommandOptions
{
    [Value(0)] public string StatName { get; set; } = "";
}
