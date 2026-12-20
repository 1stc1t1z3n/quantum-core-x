namespace QuantumCore.API.Game.Party;

public interface IPartyManager
{
    PartyData? GetPartyByMemberId(uint playerId);

    /// <summary>
    /// Adds the guest to the leader's party, creating it if the leader has none. Returns null when the guest is
    /// already in a party, the "leader" is a member of someone else's party, or the party is full.
    /// </summary>
    PartyData? Join(uint leaderId, string leaderName, uint guestId, string guestName, out bool created);

    /// <summary>
    /// Removes the player from <paramref name="party"/> (nothing happens if they are not in it). Like the original
    /// there is no leader hand-over: the party is disbanded when the leader leaves or fewer than 2 would remain.
    /// Returns the members before the change (empty if nothing was removed).
    /// </summary>
    (IReadOnlyList<PartyMember> Before, bool Disbanded) RemoveMember(PartyData party, uint playerId);

    /// <summary>
    /// False when the same invite is still pending (it expires after 10 s). <paramref name="invite"/> names this
    /// invite for <see cref="ExpireInvite"/>.
    /// </summary>
    bool TryAddPendingInvite(uint inviteeId, uint leaderId, out long invite);

    /// <summary>
    /// The invite's timer: drops <paramref name="invite"/> once it is 10 s old, like the original's
    /// party_invite_event. Returns <see cref="TimeSpan.Zero"/> when it was dropped now, the time it still has when it
    /// is younger, or null when it is gone (answered, a player logged out, or replaced by a newer invite).
    /// </summary>
    TimeSpan? ExpireInvite(uint inviteeId, uint leaderId, long invite);

    /// <summary>Removes the invite; true only if it existed and had not expired.</summary>
    bool TakePendingInvite(uint inviteeId, uint leaderId);

    /// <summary>Drops every pending invite sent to or by the player (on logout).</summary>
    void ClearPendingInvites(uint playerId);
}
