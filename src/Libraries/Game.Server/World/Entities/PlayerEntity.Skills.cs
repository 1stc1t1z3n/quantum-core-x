using System.Diagnostics.CodeAnalysis;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Skills;

namespace QuantumCore.Game.World.Entities;

// What the damage of a skill needs from the player: the weapon and the arrows worn, the clock, who may be hurt.
public partial class PlayerEntity
{
    /// <summary>The immunities the equipment and the affects give: stun and slow</summary>
    internal override uint ImmuneFlags =>
        (GetBonus(EApplyType.IMMUNE_STUN) != 0 ? ImmuneStun : 0) | (GetBonus(EApplyType.IMMUNE_SLOW) != 0 ? ImmuneSlow : 0);

    /// <summary>The server's clock in ms, the one the hit pace and the skill windows are measured with</summary>
    internal double ClockMs => Connection.Server.Clock.Elapsed.TotalMilliseconds;

    /// <summary>The weapon worn, or null (bare hands)</summary>
    internal ItemData? WornWeapon()
    {
        var weapon = Inventory.EquipmentWindow.Weapon;
        return weapon is null ? null : _itemManager.GetItem(weapon.ItemId);
    }

    /// <summary>
    /// Whether this player may hurt <paramref name="victim"/> with a skill: alive, not itself, not an NPC, not in or
    /// out of a zone without PvP, and a player only in the cases PvP allows (another empire, a duel, never the party).
    /// The same checks as a normal hit, in the same order, so a refused one keeps no duel alive.
    /// </summary>
    internal bool CanHurt(IEntity victim)
    {
        if (victim.Dead || victim == this) return false;
        if (victim is MonsterEntity { Proto.Type: QuantumCore.API.Game.Types.Entities.EEntityType.NPC }) return false;
        if (InSafeZone(this, victim)) return false;
        return victim is not IPlayerEntity other || _pvp.CanAttack(this, other);
    }

    /// <summary>
    /// Whether a buff or a heal of this player may go to <paramref name="ally"/>: alive, of the same empire, on the same
    /// map, in the view of this player and within the skill's reach (its target range, the view distance when the
    /// table gives none), and not the opponent of a duel. Party or not; there are no guild wars on the server yet.
    /// </summary>
    internal bool CanSupport(PlayerEntity ally, SkillData skill)
    {
        ArgumentNullException.ThrowIfNull(ally);
        ArgumentNullException.ThrowIfNull(skill);
        if (ally.Dead || ally == this || ally.Empire != Empire || ally.Map is null || ally.Map != Map) return false;
        if (_pvp.IsDueling(ally)) return false; // nobody from outside heals or buffs a duelist (the duel's own are enemies)

        var reach = skill.TargetRange > 0 ? skill.TargetRange + 49L : VIEW_DISTANCE;
        if (DistanceTo(ally) > reach) return false;
        foreach (var other in NearbyEntities)
        {
            if (ReferenceEquals(other, ally)) return true;
        }

        return false;
    }

    /// <summary>
    /// The bow and the arrows worn when a skill needs one: a bow, and an
    /// arrow stack that is not held by a trade or a write.
    /// </summary>
    internal bool TryGetBowAndArrows([NotNullWhen(true)] out ItemData? bow, [NotNullWhen(true)] out ItemData? arrow,
        [NotNullWhen(true)] out ItemInstance? arrows)
    {
        bow = null;
        arrow = null;
        arrows = null;
        var equipment = Inventory.EquipmentWindow;
        var stack = equipment.GetItem(EquipmentSlot.ARROW);
        var weapon = WornWeapon();
        var arrowProto = stack is null ? null : _itemManager.GetItem(stack.ItemId);
        if (stack is not { Count: > 0 } || weapon is null || !weapon.IsType(EItemType.WEAPON) ||
            weapon.Subtype != (byte)EWeaponType.BOW || arrowProto is null || !arrowProto.IsType(EItemType.WEAPON) ||
            arrowProto.Subtype != (byte)EWeaponType.ARROW || IsHeld(stack))
        {
            return false;
        }

        (bow, arrow, arrows) = (weapon, arrowProto, stack);
        return true;
    }

    /// <summary>The damage of the arrow a bow skill's formula calls <c>atk</c> (the defence left to the table)</summary>
    internal int SkillArrowDamage(IEntity victim, ItemData bow, ItemData arrow) =>
        ArrowDamage(victim, bow, arrow, DistanceTo(victim), ignoreDefence: true);

    /// <summary>One arrow spent by a bow skill</summary>
    internal void SpendArrow(ItemInstance arrows) => UseArrow(arrows);

    /// <summary>
    /// A skill's shot (the original's Shoot with the skill's number): at the target of FlyTargeting and then the ones
    /// AddFlyTargeting added, each a hit of the skill, and an arrow of the bow for the archer's. The skill must have been
    /// used (<see cref="PlayerSkills.UseActiveSkill"/>): the cast says how many hits it still has.
    /// </summary>
    private void ShootSkill(ESkill skill, uint first, PvpManager pvp)
    {
        _ = pvp; // the zone and the duel are checked in CanHurt, the same for every hit
        try
        {
            if (Skills is not PlayerSkills skills) return;
            if (first != 0 && Map?.GetEntity(first) is { } main) skills.HitWithSkill(skill, main, byShot: true);
            for (var i = 0; i < _addedFlyTargets.Count; i++)
            {
                if (Map?.GetEntity(_addedFlyTargets[i]) is { } victim) skills.HitWithSkill(skill, victim, byShot: true);
            }
        }
        finally
        {
            _addedFlyTargets.Clear();
        }
    }

    private readonly List<uint> _addedFlyTargets = [];
    private const int MaxFlyTargets = 32;

    /// <summary>The extra targets of the next shots (AddFlyTargeting), as many as the shot can use</summary>
    internal void AddFlyTarget(uint vid)
    {
        if (_addedFlyTargets.Count < MaxFlyTargets) _addedFlyTargets.Add(vid);
    }
}
