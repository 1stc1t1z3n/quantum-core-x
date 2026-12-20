using CommandLine;
using QuantumCore.API.Game;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;

namespace QuantumCore.Game.Commands;

[Command("pvp", "Ask another player for a duel, or accept theirs")]
[CommandNoPermission]
public class PvpCommand : ICommandHandler<PvpCommandOptions>
{
    private readonly IWorld _world;
    private readonly PvpManager _pvp;

    public PvpCommand(IWorld world, PvpManager pvp)
    {
        _world = world;
        _pvp = pvp;
    }

    public Task ExecuteAsync(CommandContext<PvpCommandOptions> context)
    {
        IPlayerEntity? target;
        if (uint.TryParse(context.Arguments.Target, out var vid))
            target = _world.GetPlayerById(vid);
        else
            target = _world.GetPlayer(context.Arguments.Target);

        if (target is null)
        {
            context.Player.SendChatInfo("Player not found");
            return Task.CompletedTask;
        }

        _pvp.Request(context.Player, target);
        return Task.CompletedTask;
    }
}

public class PvpCommandOptions
{
    [Value(0, Required = true)] public string Target { get; set; } = "";
}
