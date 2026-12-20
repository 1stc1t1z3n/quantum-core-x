using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets.Party;

namespace QuantumCore.Game;

internal enum PartyJoinError
{
    None,
    DifferentEmpire,
    LevelGap,
    AlreadyInParty,
    PartyFull
}

/// <summary>Party rules and notifications of the original, shared by the party handlers and the world.</summary>
internal static class PartyRules
{
    public const int MaxLevelGap = 30;

    public const string LevelGapMessage = "<Grupo> Só podes convidar jogadores até 30 níveis acima ou abaixo do teu.";
    public const string FullMessage = "<Grupo> Não podes convidar mais membros para o grupo.";
    public const string DisbandedMessage = "<Grupo> O grupo foi desfeito.";

    public static string DeclinedMessage(string name) => $"<Grupo> {name} recusou o convite para o grupo.";

    // PartyUpdate.PercentHp the original sends for a member who is offline
    private const byte OfflineHp = 255;

    /// <summary>Checked when the leader invites and again when the guest accepts.</summary>
    public static PartyJoinError CheckJoin(IPlayerEntity leader, IPlayerEntity guest, IPartyManager parties)
    {
        if (leader.Player.Empire != guest.Player.Empire) return PartyJoinError.DifferentEmpire;
        // ponytail: there are no dungeons yet; once they exist, block inviting and accepting while the leader is in one
        if (Math.Abs(leader.Player.Level - guest.Player.Level) > MaxLevelGap) return PartyJoinError.LevelGap;
        if (parties.GetPartyByMemberId(guest.Player.Id) is not null) return PartyJoinError.AlreadyInParty;
        if (parties.GetPartyByMemberId(leader.Player.Id)?.Members.Count >= PartyData.MaxMembers)
            return PartyJoinError.PartyFull;
        return PartyJoinError.None;
    }

    /// <summary>Shows an online player the whole party and shows them to every online member (join and login).</summary>
    public static void Link(PartyData party, IPlayerEntity player, IWorld world)
    {
        player.SetParty(party);
        var me = player.Player;
        foreach (var member in party.Members)
        {
            player.Connection.Send(new PartyAdd { Pid = member.Id, Name = member.Name });
            if (member.Id == me.Id) continue;

            var other = world.GetPlayerByPid(member.Id);
            if (other is null)
            {
                player.Connection.Send(new PartyUpdate { Pid = member.Id, PercentHp = OfflineHp });
                continue;
            }

            player.Connection.Send(new PartyLink { Pid = member.Id, Vid = other.Vid });
            player.Connection.Send(new PartyUpdate { Pid = member.Id, PercentHp = other.HealthPercentage });
            other.Connection.Send(new PartyAdd { Pid = me.Id, Name = me.Name });
            other.Connection.Send(new PartyLink { Pid = me.Id, Vid = player.Vid });
            other.Connection.Send(new PartyUpdate { Pid = me.Id, PercentHp = player.HealthPercentage });
        }

        player.Connection.Send(new PartyParameterOut { DistributeMode = party.DistributeMode });
    }

    /// <summary>Re-shows the party to a player who logs in while still a member.</summary>
    public static void OnLogin(IPlayerEntity player, IPartyManager parties, IWorld world)
    {
        var party = parties.GetPartyByMemberId(player.Player.Id);
        if (party is not null) Link(party, player, world);
    }

    /// <summary>On logout the player stays in the party as offline; the others see them unlinked.</summary>
    public static void OnLogout(IPlayerEntity player, IPartyManager parties, IWorld world)
    {
        parties.ClearPendingInvites(player.Player.Id);
        var party = parties.GetPartyByMemberId(player.Player.Id);
        if (party is null) return;

        player.SetParty(null);
        foreach (var member in party.Members)
        {
            if (member.Id == player.Player.Id) continue;
            world.GetPlayerByPid(member.Id)?.Connection
                .Send(new PartyUnlink { Pid = player.Player.Id, Vid = player.Vid });
        }
    }

    /// <summary>Tells the members who were in the party (<paramref name="before"/>) that someone left or it ended.</summary>
    public static void NotifyRemoval(IReadOnlyList<PartyMember> before, bool disbanded, uint removedId, IWorld world)
    {
        foreach (var member in before)
        {
            var player = world.GetPlayerByPid(member.Id);
            if (player is null) continue;

            if (disbanded)
            {
                // The client leaves the party when it gets PartyRemove with its own PID
                player.Connection.Send(new PartyRemove { Pid = member.Id });
                player.SendChatInfo(DisbandedMessage);
                player.SetParty(null);
                continue;
            }

            player.Connection.Send(new PartyRemove { Pid = removedId });
            if (member.Id == removedId) player.SetParty(null);
        }
    }
}
