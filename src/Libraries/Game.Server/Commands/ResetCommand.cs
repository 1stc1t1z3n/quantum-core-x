using QuantumCore.API.Game;
using QuantumCore.API.Game.Types.Entities;

namespace QuantumCore.Game.Commands;

[Command("r", "Resets the players hp + sp to their max")]
[Command("reset", "Resets the players hp + sp to their max")]
public class ResetCommand : ICommandHandler
{
    public Task ExecuteAsync(CommandContext context)
    {
        context.Player.Health = context.Player.GetPoint(EPoint.MAX_HP);
        context.Player.Mana = context.Player.GetPoint(EPoint.MAX_SP);
        context.Player.SendPoints();

        return Task.CompletedTask;
    }
}
