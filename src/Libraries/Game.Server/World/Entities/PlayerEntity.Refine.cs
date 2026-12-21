using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PlayerUtils;

namespace QuantumCore.Game.World.Entities;

// The refine at the blacksmith or with a scroll (F2-03, docs/design/melhoria-de-itens.md): the window, the rules and the draw
// are in ItemRefinement; what has to touch the player's own state (rows, gold, client) is here.
public partial class PlayerEntity
{
    private ItemRefinement? _refinement;

    /// <summary>The refine the player has open (an offer waiting for the confirmation), if any</summary>
    internal ItemRefinement Refinement => _refinement ??= new ItemRefinement(_itemManager,
        _scope.ServiceProvider.GetService<RefineTables>() ?? RefineTables.Empty);

    /// <summary>
    /// The result of a refine, in one write unit with everything it costs: <paramref name="uses"/> (materials and the
    /// scroll) used up, <paramref name="target"/> destroyed (<paramref name="destroy"/>) or turned into
    /// <paramref name="vnum"/> (0: unchanged), and <paramref name="gold"/> paid. The database gets all or nothing;
    /// the client and the cache follow only after the commit. A refusal puts every count, the vnum and the gold back
    /// and throws <see cref="DeadLetterException"/>. Every item in it is held (<see cref="Inventory.Mark"/>) until
    /// it is decided.
    /// </summary>
    internal async Task RefineAsync(IReadOnlyList<(ItemInstance Item, byte Uses)> uses, ItemInstance target,
        uint vnum, bool destroy, uint gold)
    {
        ArgumentNullException.ThrowIfNull(uses);
        ArgumentNullException.ThrowIfNull(target);
        using var move = MoveScope.Begin(destroy ? MoveReason.UpgradeFailed : MoveReason.UpgradeSuccess);
        foreach (var (item, _) in uses) Bag.Mark(item);
        Bag.Mark(target);
        try
        {
            await RefineMarkedAsync(uses, target, vnum, destroy, gold);
        }
        finally
        {
            Bag.Unmark(target);
            foreach (var (item, _) in uses) Bag.Unmark(item);
        }
    }

    private async Task RefineMarkedAsync(IReadOnlyList<(ItemInstance Item, byte Uses)> uses, ItemInstance target,
        uint vnum, bool destroy, uint gold)
    {
        var counts = new byte[uses.Count];
        for (var i = 0; i < uses.Count; i++) counts[i] = uses[i].Item.Count;
        var oldVnum = target.ItemId;
        uint charged = 0;
        try
        {
            using var unit = BeginWriteUnit();
            if (destroy)
            {
                await _itemRepository.DeleteItemAsync(target);
            }
            else if (vnum != 0)
            {
                target.ItemId = vnum;
                await _itemRepository.SaveItemToDatabaseAsync(target);
            }

            foreach (var (item, use) in uses)
            {
                if (item.Count == use)
                {
                    await _itemRepository.DeleteItemAsync(item);
                }
                else
                {
                    item.Count -= use;
                    await _itemRepository.SaveItemToDatabaseAsync(item);
                }
            }

            if (gold != 0)
            {
                var before = Player.Gold;
                AddPoint(EPoint.GOLD, -(int)gold);
                charged = before - Player.Gold;
            }

            await unit.CommitAsync();
        }
        catch
        {
            target.ItemId = oldVnum;
            for (var i = 0; i < uses.Count; i++) uses[i].Item.Count = counts[i];
            // Gives back only what was charged (as UseOneOnAsync): a gold change meanwhile stays
            Player.Gold += charged;
            throw;
        }

        if (gold != 0) this.SendPoints();
        if (destroy)
        {
            await RemoveAndForgetAsync(target);
        }
        else
        {
            this.SendItem(target);
        }

        for (var i = 0; i < uses.Count; i++)
        {
            var used = uses[i].Item;
            if (counts[i] == uses[i].Uses) await RemoveAndForgetAsync(used);
            else this.SendItem(used);
        }
    }

    private async Task RemoveAndForgetAsync(ItemInstance item)
    {
        RemoveItem(item);
        this.SendRemoveItem(item.Window, (ushort)item.Position);
        await item.DestroyAsync(_cacheManager);
    }
}
