using QuantumCore.API.Game;

namespace QuantumCore.Game.Commands;

// Like the original's do_stat_reset (GM): 12 /stat- resets, the stats stay; /stat_reset_full is the full reset
[Command("stat_reset", "Set the stat resets (/stat-) to 12")]
public class StatResetCommand : ICommandHandler
{
    internal const uint Resets = 12;

    public Task ExecuteAsync(CommandContext context)
    {
        context.Player.Player.StatResetCount = Resets;
        context.Player.SendPoints();
        return Task.CompletedTask;
    }
}
