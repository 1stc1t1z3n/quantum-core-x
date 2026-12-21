using QuantumCore.API.Game;
using QuantumCore.API.Game.World;

namespace QuantumCore.Game.Commands;

[Command("logout", "Logout from the game")]
[CommandNoPermission]
public class LogoutCommand : ICommandHandler
{
    private readonly IWorld _world;

    public LogoutCommand(IWorld world)
    {
        _world = world;
    }

    public async Task ExecuteAsync(CommandContext context)
    {
        context.Player.SendChatInfo("Logging out. Please wait.");
        await _world.DespawnPlayerAsync(context.Player);
        // the close ends the session: it frees the account key only while the key is this session's
        context.Player.Disconnect();
    }
}