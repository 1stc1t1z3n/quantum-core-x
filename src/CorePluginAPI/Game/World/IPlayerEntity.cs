using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;

namespace QuantumCore.API.Game.World;

public interface IPlayerEntity : IEntity
{
    long Mana { get; set; }
    string Name { get; }
    IGameConnection Connection { get; }
    PlayerData Player { get; }
    IInventory Inventory { get; }
    IList<Guid> Groups { get; }
    IShop? Shop { get; set; }
    IQuickSlotBar QuickSlotBar { get; }
    IPlayerSkills Skills { get; }
    IQuest? CurrentQuest { get; set; }
    Dictionary<string, IQuest> Quests { get; }
    EAntiFlags AntiFlagClass { get; }
    EAntiFlags AntiFlagGender { get; }

    /// <summary>
    /// The visual effects of the affects on (the original's m_afAffectFlag, dwAffectFlag[2] of CharacterAdd and
    /// CharacterUpdate): bit n is the client's affect n, as <see cref="Types.Skills.EAffectFlags"/>
    /// </summary>
    ulong AffectFlags { get; }

    Task LoadAsync();
    Task ReloadPermissionsAsync();
    T? GetQuestInstance<T>() where T : class, IQuest;
    void Respawn(bool town);
    void Teleport(int x, int y);
    void AddPoint(EPoint point, int value);

    /// <summary>Alignment (rank) in internal units, −200000 to 200000; the client shows a tenth of it</summary>
    int Alignment { get; }

    /// <summary>
    /// Adds to the alignment (internal units), within −200000 and 200000, like the original's UpdateAlignment: the
    /// player and those near him get a character update when the shown tenth changes.
    /// </summary>
    void AddAlignment(int amount);
    void SetPoint(EPoint point, uint value);
    Task DropItemAsync(ItemInstance item, byte count);
    Task PickupAsync(IGroundItem groundItem);
    /// <summary>
    /// Completes when the gold is on the ground (after the lower gold is saved); throws if it was refused. Inside a
    /// write unit (<c>BeginWriteUnit</c>) the save joins the unit and is not waited for: the gold is on the ground
    /// before the unit commits.
    /// </summary>
    Task DropGoldAsync(uint amount);
    ItemInstance? GetItem(WindowType window, ushort position);
    bool IsSpaceAvailable(ItemInstance item, WindowType window, ushort position);
    bool IsEquippable(ItemInstance item);
    Task<bool> DestroyItemAsync(ItemInstance item);

    /// <summary>
    /// Takes <paramref name="count"/> of this instance (a quest consuming a given item). False, taking nothing, if
    /// the player is dead or the instance is no longer in his inventory with that many (dropped, sold, destroyed or
    /// split while the dialog waited). The check and the removal happen before the first await; only the
    /// persistence follows.
    /// </summary>
    Task<bool> TakeItemAsync(ItemInstance item, byte count);
    void RemoveItem(ItemInstance item);
    /// <summary>Server-side (window, position) to the slot id the original client expects.</summary>
    (WindowType Window, ushort Position) ToClientItemPosition(WindowType internalWindow, long internalPosition);

    /// <summary>Client slot id to the server-side (window, position).</summary>
    (WindowType Window, ushort Position) ToInternalItemPosition(WindowType clientWindow, ushort clientPosition);

    Task SetItemAsync(ItemInstance item, WindowType window, ushort position);
    void Disconnect();
    Task OnDespawnAsync();
    Task CalculatePlayedTimeAsync();
    int GetMobItemRate();
    bool HasUniqueItemEquipped(uint itemProtoId);
    bool HasUniqueGroupItemEquipped(uint itemProtoId);
    int GetPremiumRemainSeconds(EPremiumType type);
    bool IsUsableSkillMotion(ESkill motion);
    Task RefreshGuildAsync();
    PartyData? Party { get; }
    void SetParty(PartyData? party);
    void RecalculateStatusPoints();

    /// <summary>Max HP/SP from the job, the kept per-level draws and HT/IQ; current HP/SP never above them</summary>
    void RecalculateMaxHpSp();
}