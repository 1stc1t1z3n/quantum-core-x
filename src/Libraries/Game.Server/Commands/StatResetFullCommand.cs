using QuantumCore.API;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Types.Entities;

namespace QuantumCore.Game.Commands;

// The original's point reset (ResetPoint, the quest's pc.reset_point): stats back to the job's, the status points
// given again, full HP and SP
[Command("stat_reset_full", "Reset all stats, get back the stat points and fill HP/SP")]
public class StatResetFullCommand : ICommandHandler
{
    private readonly IJobManager _jobManager;

    public StatResetFullCommand(IJobManager jobManager)
    {
        _jobManager = jobManager;
    }

    public Task ExecuteAsync(CommandContext context)
    {
        var job = _jobManager.Get(context.Player.Player.PlayerClass);

        if (job is null)
        {
            throw new InvalidOperationException(
                $"No job for class {context.Player.Player.PlayerClass} found. Ensure you added a job config for it");
        }

        context.Player.Player.Ht = job.Ht;
        context.Player.Player.Dx = job.Dx;
        context.Player.Player.Iq = job.Iq;
        context.Player.Player.St = job.St;
        context.Player.Player.AvailableStatusPoints = 0;
        context.Player.Player.GivenStatusPoints = 0;
        context.Player.RecalculateStatusPoints();
        context.Player.RecalculateMaxHpSp(); // HT and IQ changed, like AddPoint(HT/IQ) does
        // S1-67: full HP and SP after the reset, like the original's point reset (ResetPoint)
        context.Player.Health = context.Player.GetPoint(EPoint.MAX_HP);
        context.Player.Mana = context.Player.GetPoint(EPoint.MAX_SP);
        context.Player.SendPoints();

        return Task.CompletedTask;
    }
}