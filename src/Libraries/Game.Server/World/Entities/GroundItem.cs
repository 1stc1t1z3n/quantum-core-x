using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;

namespace QuantumCore.Game.World.Entities;

public class GroundItem : Entity, IGroundItem
{
    private readonly ItemInstance _item;
    private readonly uint _amount;
    private int _claimed;

    /// <summary>Time on the ground of drops (monster and player items), like the original StartDestroyEvent</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Gold dropped by a player (original: 150 s, 60 s in Brazil)</summary>
    public static readonly TimeSpan GoldDropLifetime = TimeSpan.FromSeconds(150);

    /// <summary>How long only the owner can pick up a monster drop (original SetOwnership default)</summary>
    public static readonly TimeSpan OwnershipTime = TimeSpan.FromSeconds(10);

    public ItemInstance Item => _item;
    public uint Amount => _amount;

    /// <summary>Set until the ownership timer ends; written on the tick, read by pickup</summary>
    public string? OwnerName { get; private set; }

    // Timers in the map's EventSystem, cancelled when the item leaves the map (0 = none)
    internal long DestroyEventId { get; set; }
    internal long OwnershipEventId { get; set; }

    public GroundItem(IAnimationManager animationManager, uint vid, ItemInstance item, uint amount,
        string? ownerName = null) : base(animationManager, vid)
    {
        _item = item;
        _amount = amount;
        OwnerName = ownerName;
    }

    // Atomic because pickup handlers still run on the connection threads (ADR-001 not done yet).
    public bool TryClaim() => Interlocked.Exchange(ref _claimed, 1) == 0;

    public void ReleaseClaim() => Volatile.Write(ref _claimed, 0);

    /// <summary>Ownership ended: anyone can pick it up, and the players around see it unowned.</summary>
    internal void ClearOwnership()
    {
        OwnershipEventId = 0;
        OwnerName = null;
        foreach (var entity in NearbyEntities)
        {
            if (entity is IPlayerEntity player)
            {
                player.Connection.Send(new ItemOwnership { Vid = Vid, Player = "" });
            }
        }
    }

    public override EEntityType Type { get; }

    public override byte HealthPercentage { get; }

    protected override void OnNewNearbyEntity(IEntity entity)
    {
    }

    protected override void OnRemoveNearbyEntity(IEntity entity)
    {
    }

    public override void OnDespawn()
    {
    }

    public override void ShowEntity(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.Send(new GroundItemAdd
        {
            PositionX = PositionX, PositionY = PositionY, Vid = Vid, ItemId = _item.ItemId
        });
        connection.Send(new ItemOwnership { Vid = Vid, Player = OwnerName ?? "" });
    }

    public override void HideEntity(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.Send(new GroundItemRemove { Vid = Vid });
    }

    public override uint GetPoint(EPoint point)
    {
        throw new NotImplementedException();
    }

    public override EBattleType GetBattleType()
    {
        throw new NotImplementedException();
    }

    public override int GetMinDamage()
    {
        throw new NotImplementedException();
    }

    public override int GetMaxDamage()
    {
        throw new NotImplementedException();
    }

    public override int GetBonusDamage()
    {
        throw new NotImplementedException();
    }

    public override void AddPoint(EPoint point, int value)
    {
    }

    public override void SetPoint(EPoint point, uint value)
    {
    }
}