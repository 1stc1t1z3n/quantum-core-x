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
        if (guild is null)
        {
            invitee.SendChatInfo("Guild does not exist.");
            return;
        }

        if (invitee.Player.GuildId == guild.Id)
        {
            invitee.SendChatInfo("You are already member in the guild.");
            return;
        }

        var (inviteExists, inviterId) = _guildManager.GetPendingInvite(invitee.Player.Id, guildId);
        if (!inviteExists)
        {
            invitee.SendChatInfo("You have not been invited to this guild.");
            return;
        }
        _guildManager.ClearInvite(invitee.Player.Id);

        if (ctx.Packet.WantsToJoin)
        {
            var penalty = await _guildManager.GetJoinPenaltyAsync(invitee.Player.Id, token);
            if (penalty.GetInviteRefusal() is { } refusal)
            {
                invitee.SendChatInfo(refusal);
                return;
            }

            var status = guild.CanJoinGuild(invitee);

            switch (status)
            {
                case EGuildJoinStatusCode.ALREADY_IN_ANY_GUILD:
                    invitee.SendChatInfo("You are already in a guild.");
                    return;
                case EGuildJoinStatusCode.GUILD_FULL:
                    invitee.SendChatInfo("The target guild is full.");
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
            inviter?.SendChatInfo($"{invitee.Player.Name} declined your guild invitation.");
        }
    }
}
