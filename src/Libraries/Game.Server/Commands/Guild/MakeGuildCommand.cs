using CommandLine;
using QuantumCore.API;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.Commands.Guild;

[Command("makeguild", "Create guild")]
public class GuildCreateCommand : ICommandHandler<GuildCreateCommandOptions>
{
    private readonly IGuildManager _guildManager;

    public GuildCreateCommand(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(CommandContext<GuildCreateCommandOptions> context)
    {
        if (!Names.IsValid(context.Arguments.Name, 2, 12))
        {
            context.Player.SendChatInfo("Guild name must be 2 to 12 letters or digits");
            return;
        }

        var penalty = await _guildManager.GetJoinPenaltyAsync(context.Player.Player.Id);
        if (penalty.DisbandDays > 0)
        {
            context.Player.SendChatInfo(
                $"[Guild] After disbanding a guild, you cannot create a new one for {penalty.DisbandDays} days.");
            return;
        }

        if (penalty.WithdrawDays > 0)
        {
            context.Player.SendChatInfo(
                $"[Guild] After leaving a guild, you cannot create a new one for {penalty.WithdrawDays} days.");
            return;
        }

        if (await _guildManager.GetGuildByNameAsync(context.Arguments.Name) is not null)
        {
            context.Player.SendChatInfo("Guild name already in use");
            return;
        }

        if (context.Player.Player.GuildId is not null)
        {
            context.Player.SendChatInfo("Player already in a guild");
            return;
        }

        var player = context.Player.Player;
        GuildData guild;
        try
        {
            guild = await _guildManager.CreateGuildAsync(context.Arguments.Name, player.Id);
        }
        catch (NameInUseException)
        {
            // the same answer as the name check: another create took it in between (the database decided)
            context.Player.SendChatInfo("Guild name already in use");
            return;
        }

        foreach (var nearbyPlayer in context.Player.NearbyPlayers)
        {
            nearbyPlayer.Connection.Send(new GuildName { Id = guild.Id, Name = guild.Name });
        }

        await context.Player.RefreshGuildAsync();
    }
}

public class GuildCreateCommandOptions
{
    [Value(0)] public string? Name { get; set; }
}