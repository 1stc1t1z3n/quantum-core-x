using Microsoft.Extensions.Logging;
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
    private readonly ILogger<GuildExperienceInvestHandler> _logger;

    public GuildExperienceInvestHandler(IGuildManager guildManager, IGuildExperienceManager experienceManager,
        ILogger<GuildExperienceInvestHandler> logger)
    {
        _logger = logger;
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
            player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        var amount = ctx.Packet.Amount / 100 * 100; // round to 100s
        if (amount == 0) return;
        if (player.Player.Experience < amount)
        {
            player.SendChatInfo("[Guild] Não tens experiência suficiente.");
            return;
        }

        var guild = await _guildManager.GetGuildByIdAsync(guildId, token);
        if (guild is null)
        {
            player.SendChatInfo("[Guild] Não pertences a nenhuma guild.");
            return;
        }

        // only what fits up to the maximum level is charged
        amount = Math.Min(amount, GuildManager.Absorb(_experienceManager, guild.Level, guild.Experience, amount).Used);
        if (amount == 0)
        {
            player.SendChatInfo("[Guild] A guild já está no nível máximo.");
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

        uint taken;
        try
        {
            taken = await _guildManager.AddExperienceAsync(player.Player.Id, guildId, amount, token);
        }
        catch (WriteOutcomeUnknownException)
        {
            // the guild may have it: giving it back could make the experience twice
            _logger.LogError("Guild experience of player {PlayerId} may or may not have been written", player.Player.Id);
            return;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "The guild did not take the experience of player {PlayerId}", player.Player.Id);
            taken = 0; // failed before its commit: nothing was written, so it is given back
        }

        if (taken < amount)
        {
            // left the guild meanwhile, another donation filled the level, or the guild failed: not charged
            player.SetPoint(EPoint.EXPERIENCE, player.Player.Experience + (amount - taken));
            player.SendPoints();
            try
            {
                await player.SavePlayerCommittedAsync();
            }
            catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException or WriteOutcomeUnknownException)
            {
                _logger.LogError(e, "Giving back {Amount} guild experience to player {PlayerId} was not saved",
                    amount - taken, player.Player.Id);
                return;
            }
        }

        if (taken == 0) return;
        guild = await _guildManager.GetGuildByIdAsync(guildId, token);
        if (guild is null || player.Map is not { } map) return;
        foreach (var p in map.World.GetGuildMembers(guildId))
        {
            p.Connection.SendGuildInfo(guild);
        }
    }
}
