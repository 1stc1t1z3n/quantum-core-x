using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildExperienceInvestHandler : IGamePacketHandler<GuildExperienceInvestPacket>
{
    private readonly IGuildManager _guildManager;
    private readonly IGuildExperienceManager _experienceManager;

    public GuildExperienceInvestHandler(IGuildManager guildManager, IGuildExperienceManager experienceManager)
    {
        _guildManager = guildManager;
        _experienceManager = experienceManager;
    }

    /// <summary>
    /// The player's experience is committed first, the guild takes it after (one transaction): a crash in between
    /// loses the donation and never creates experience. What the guild did not take is given back.
    /// </summary>
    public async Task ExecuteAsync(GamePacketContext<GuildExperienceInvestPacket> ctx,
        CancellationToken token = default)
    {
        if (ctx.Connection.Player is not PlayerEntity player) return;
        if (player.Player.GuildId is not { } guildId)
        {
            player.SendChatInfo("You are not in a guild.");
            return;
        }

        var amount = ctx.Packet.Amount / 100 * 100; // round to 100s
        if (amount == 0) return;
        if (player.Player.Experience < amount)
        {
            player.SendChatInfo("You don't have enough experience.");
            return;
        }

        var guild = await _guildManager.GetGuildByIdAsync(guildId, token);
        if (guild is null)
        {
            player.SendChatInfo("You are not in a guild.");
            return;
        }

        // only what fits up to the maximum level is charged
        amount = Math.Min(amount, GuildManager.Absorb(_experienceManager, guild.Level, guild.Experience, amount).Used);
        if (amount == 0)
        {
            player.SendChatInfo("Guild is already at max level.");
            return;
        }

        // no await between the check and the charge: two packets of the player cannot spend the same experience
        if (player.Player.GuildId != guildId || player.Player.Experience < amount) return;
        player.SetPoint(EPoint.EXPERIENCE, player.Player.Experience - amount);
        player.SendPoints();
        try
        {
            await player.SavePlayerCommittedAsync();
        }
        catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
        {
            return; // refused or stopped: the session is ending and the guild got nothing
        }

        var taken = await _guildManager.AddExperienceAsync(player.Player.Id, amount, token);
        if (taken < amount)
        {
            // left the guild meanwhile, or another donation filled the level: not charged
            player.SetPoint(EPoint.EXPERIENCE, player.Player.Experience + (amount - taken));
            player.SendPoints();
            await player.SavePlayerCommittedAsync();
        }

        if (taken == 0) return;
        guild = await _guildManager.GetGuildByIdAsync(guildId, token);
        foreach (var p in player.Map!.World.GetGuildMembers(guildId))
        {
            p.Connection.SendGuildInfo(guild!);
        }
    }
}
