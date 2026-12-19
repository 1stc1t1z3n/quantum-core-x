namespace QuantumCore.API.Game.Party;

public sealed record PartyMember(uint Id, string Name);

public class PartyData
{
    public const int MaxMembers = 8;

    public uint LeaderId { get; init; }
    public byte DistributeMode { get; set; }

    /// <summary>
    /// Members, online or not. Only <see cref="IPartyManager"/> replaces this list, under its lock, and it is never
    /// changed in place: a reader on any thread always iterates a consistent snapshot.
    /// </summary>
    public IReadOnlyList<PartyMember> Members { get; set; } = [];

    public bool IsMember(uint playerId) => Members.Any(m => m.Id == playerId);
}
