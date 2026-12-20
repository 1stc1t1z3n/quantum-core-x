using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.API.Packets.Guild;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;

namespace QuantumCore.Game.PacketHandlers.Game.Guild;

public class GuildInviteResponseHandler : IGamePacketHandler<GuildInviteResponse>
{
    private readonly IGuildManager _guildManager;

    public GuildInviteResponseHandler(IGuildManager guildManager)
    {
        _guildManager = guildManager;
    }

    public async Task ExecuteAsync(GamePacketContext<GuildInviteResponse> ctx, CancellationToken token = default)
    {
        var guildId = ctx.Packet.GuildId;
        var guild = await _guildManager.GetGuildByIdAsync(guildId, token);

        var invitee = ctx.Connection.Player!;
        if (guild is null) return; // the original ignores an answer for a guild it does not find

        // no live invite (never sent, answered or older than 10 s): ignored, as the original
        var (inviteExists, inviterId) = _guildManager.GetPendingInvite(invitee.Player.Id, guildId);
        if (!inviteExists) return;
        _guildManager.ClearInvite(invitee.Player.Id, guildId);

        if (ctx.Packet.WantsToJoin)
        {
            // checked again, as the original's InviteAccept: the guild may be full or the player in one by now
            var penalty = await _guildManager.GetJoinPenaltyAsync(invitee.Player.Id, token);
            if (guild.GetJoinRefusal(invitee, penalty) is { } refusal)
            {
                invitee.SendChatInfo(refusal);
                return;
            }

            const byte RANK = GuildConstants.DEFAULT_JOIN_RANK;
            await _guildManager.AddMemberAsync(guildId, invitee.Player.Id, RANK, token);

            invitee.Player.GuildId = guildId;
            await invitee.RefreshGuildAsync();

            var guildMembers = invitee.Map!.World.GetGuildMembers(guildId);
            foreach (var player in guildMembers)
            {
                player.Connection.SendGuildMembers([
                    new GuildMemberData
                    {
                        Id = invitee.Player.Id,
                        Name = invitee.Player.Name,
                        Rank = RANK,
                        SpentExperience = 0,
                        Class = invitee.Player.PlayerClass,
                        Level = invitee.Player.Level,
                        IsLeader = false
                    }
                ], [invitee.Player.Id]);
                player.Connection.Send(new GuildMemberOnlinePacket { PlayerId = invitee.Player.Id });
            }
        }
        else
        {
            var inviter = invitee.Map?.World.GetPlayerByPid(inviterId);
            inviter?.SendChatInfo($"[Guild] {invitee.Player.Name} recusou o convite para a guild.");
        }
    }
}
