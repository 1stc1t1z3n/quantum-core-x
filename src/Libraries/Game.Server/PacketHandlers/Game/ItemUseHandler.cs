using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Quest;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.PacketHandlers.Game;

internal class ItemUseHandler : IGamePacketHandler<ItemUse>
{
    private const byte USE_ABILITY_UP = 7, USE_AFFECT = 8; // the original's EUseSubTypes
    private const uint AFFECT_MOV_SPEED = 200, AFFECT_ATT_SPEED = 201; // the original's EAffectTypes
    private const uint GIVE_STAT_RESET_COUNT = 70014; // the original's ITEM_GIVE_STAT_RESET_COUNT_VNUM

    private readonly IItemManager _itemManager;
    private readonly ILogger<ItemUseHandler> _logger;
    private readonly SkillsOptions _skillsOptions;

    public ItemUseHandler(IItemManager itemManager, ILogger<ItemUseHandler> logger, IOptions<GameOptions> gameOptions)
    {
        _itemManager = itemManager;
        _logger = logger;
        _skillsOptions = gameOptions.Value.Skills;
    }

    public async Task ExecuteAsync(GamePacketContext<ItemUse> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return;
        }

        _logger.LogDebug("Use item {Window},{Position}", ctx.Packet.Window, ctx.Packet.Position);

        var item = player.GetItem(ctx.Packet.Window, ctx.Packet.Position);
        if (item is null)
        {
            _logger.LogDebug("Used item not found!");
            return;
        }

        var itemProto = _itemManager.GetItem(item.ItemId);
        if (itemProto is null)
        {
            _logger.LogDebug("Cannot find item proto {ItemId}", item.ItemId);
            return;
        }

        if (player is PlayerEntity timed && timed.IsHeld(item))
        {
            return; // expired (F2-05) or in the sash window (F2-04)
        }

        if (ctx.Packet.Window == WindowType.INVENTORY && ctx.Packet.Position >= player.Inventory.Size)
        {
            if (player is PlayerEntity worn && !worn.CanUnequip(item))
            {
                player.SendChatInfo("Tira primeiro o traje da arma.");
                return;
            }

            var equippedAt = item.Position;
            player.RemoveItem(item);
            bool placed;
            try
            {
                placed = await player.Inventory.PlaceItemAsync(item);
            }
            catch (Exception e) when ((e is DeadLetterException or WriteBehindStoppedException) && player is PlayerEntity p)
            {
                p.UndoMoves((item, equippedAt, equippedAt)); // refused: back on, as the database has it
                throw;
            }

            if (placed)
            {
                player.SendRemoveItem(ctx.Packet.Window, ctx.Packet.Position);
                player.SendItem(item);
                player.SendCharacterUpdate();
            }
            else
            {
                await player.SetItemAsync(item, ctx.Packet.Window, ctx.Packet.Position);
                player.SendChatInfo("Não podes tirar o item: o inventário está cheio.");
            }
        }
        else if (player.IsEquippable(item))
        {
            var wearSlot = player.Inventory.EquipmentWindow.GetWearPosition(_itemManager, item.ItemId);

            if (wearSlot <= ushort.MaxValue)
            {
                var item2 = player.Inventory.EquipmentWindow.GetItem((ushort)wearSlot);

                if (item2 is not null)
                {
                    // Both writes in one unit: the database never has the two items in one slot, and a refusal
                    // puts both back where they were
                    var (from, from2) = (item.Position, item2.Position);
                    var entity = player as PlayerEntity;
                    // the swapped items stay held until the unit is decided: inside it SetItemAsync returns at once,
                    // so their own marks would be gone while the commit is awaited
                    entity?.Bag.Mark(item);
                    entity?.Bag.Mark(item2);
                    try
                    {
                        using var unit = entity?.BeginWriteUnit() ?? default;
                        player.RemoveItem(item);
                        player.RemoveItem(item2);

                        // Prefer placing the swapped-out equipment into the source slot.
                        // If it doesn't fit (size/layout), fall back to any free inventory slot.
                        var placedItem2 = false;
                        if (player.IsSpaceAvailable(item2, ctx.Packet.Window, ctx.Packet.Position))
                        {
                            await player.SetItemAsync(item2, ctx.Packet.Window, ctx.Packet.Position);
                            placedItem2 = true;
                        }
                        else if (await player.Inventory.PlaceItemAsync(item2))
                        {
                            placedItem2 = true;
                        }

                        if (placedItem2)
                        {
                            player.SendRemoveItem(ctx.Packet.Window, (ushort)wearSlot);
                            player.SendRemoveItem(ctx.Packet.Window, ctx.Packet.Position);
                            await player.SetItemAsync(item, ctx.Packet.Window, (ushort)wearSlot);
                            player.SendItem(item);
                            player.SendItem(item2);
                        }
                        else
                        {
                            await player.SetItemAsync(item, ctx.Packet.Window, ctx.Packet.Position);
                            await player.SetItemAsync(item2, ctx.Packet.Window, (ushort)wearSlot);
                            player.SendChatInfo("Não podes trocar o item: o inventário está cheio.");
                        }

                        try
                        {
                            await unit.CommitAsync();
                        }
                        catch (Exception e) when ((e is DeadLetterException or WriteBehindStoppedException) && entity is not null)
                        {
                            entity.UndoMoves((item, from, item.Position), (item2, from2, item2.Position));
                            throw;
                        }
                    }
                    finally
                    {
                        entity?.Bag.Unmark(item2);
                        entity?.Bag.Unmark(item);
                    }
                }
                else
                {
                    player.RemoveItem(item);
                    await player.SetItemAsync(item, WindowType.INVENTORY, (ushort)wearSlot);
                    player.SendRemoveItem(ctx.Packet.Window, ctx.Packet.Position);
                    player.SendItem(item);
                }
            }
        }
        // Skills related
        // note: Should maybe create an ItemUseHandler<ItemId> for this ? Similarly to the commands and packet handlers
        else if (itemProto.IsType(EItemType.SKILLBOOK))
        {
            var skillId = itemProto.Id == _skillsOptions.GenericSkillBookId
                ? itemProto.Sockets[0]
                : itemProto.Values[0];

            if (!Enum.TryParse<ESkill>(skillId.ToString(), out var skill))
            {
                _logger.LogWarning("Skill with Id({SkillId}) not defined", skillId);
                return;
            }

            // Like the original, the book is used up whenever the checks pass, the read may still fail. One of the
            // stack, the read (experience, skill row) and the book affects it uses up in one unit: a crash keeps all
            // or none, and if the database refuses (dead letter) the book stays and nothing is read.
            if (player is not PlayerEntity entity || entity.Skills is not PlayerSkills skills ||
                !skills.CanLearnSkillByBook(skill, out var learned))
            {
                return;
            }

            var currentTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var usedUp = skills.AffectsUsedUpByRead(learned, currentTime);
            uint spent = 0; // the experience the read takes: given back by difference, it may change during the commit
            var before = (learned.Level, learned.MasterType, learned.ReadsRequired, learned.NextReadTime);
            await entity.UseOneAsync(item,
                usedUp.Length == 0 ? null : [.. entity.AffectsToSave().Where(x => !usedUp.Contains(x.Type))],
                () =>
                {
                    var experience = entity.Player.Experience;
                    skills.ReadSkillBook(skill, learned, currentTime, useUpAffects: false);
                    spent = experience - entity.Player.Experience;
                    var delay = entity.Random.Next(_skillsOptions.SkillBookDelayMin,
                        _skillsOptions.SkillBookDelayMax + 1);
                    skills.SetSkillNextReadTime(skill, (int)currentTime + delay);
                    entity.SaveSkill(learned);
                },
                () =>
                {
                    entity.Player.Experience += spent;
                    (learned.Level, learned.MasterType, learned.ReadsRequired, learned.NextReadTime) = before;
                });
            foreach (var type in usedUp) entity.RemoveAffects(type); // already saved without them, with the book
        }
        else if (itemProto.IsType(EItemType.USE) && itemProto.Subtype == USE_AFFECT && player is PlayerEntity user &&
                 (uint)itemProto.Values[0] is PlayerSkills.AFFECT_SKILL_BOOK_BONUS or PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY)
        {
            // The original's USE_AFFECT (char_item.cpp): values are the affect type, its apply, value and duration (the
            // book affects: 512 or 513, none, 0, 536870911 s). Only the book affects for now: the others (510 mall
            // stats, 511 no death penalty) do nothing here yet, so their items are not used up. Once per type and
            // apply; one of the stack and the affect written first, in one unit: if the database refuses (dead
            // letter) the item stays and nothing is added, and a crash keeps both or neither.
            var type = (uint)itemProto.Values[0];
            var applyOn = (EApplyType)itemProto.Values[1];
            if (user.HasAffect(type, applyOn))
            {
                player.SendChatInfo("Este efeito já está ativo.");
                return;
            }

            var (value, duration) = (itemProto.Values[2], itemProto.Values[3]);
            await user.UseOneAsync(item,
                [.. user.AffectsToSave(), new AffectData(type, (byte)applyOn, value, 0, Math.Max(0, duration), 0)]);
            user.AddAffect(type, applyOn, value, 0, duration, 0, evenIfZero: true);
        }
        else if (itemProto.IsType(EItemType.USE) && itemProto.Subtype == USE_ABILITY_UP && player is PlayerEntity drinker &&
                 (EApplyType)itemProto.Values[0] is EApplyType.MOV_SPEED or EApplyType.ATTACK_SPEED)
        {
            // The original's USE_ABILITY_UP (char_item.cpp): values are the apply, its duration in s and value; a new
            // potion replaces the one that is on. One of the stack and the affect in one unit, as USE_AFFECT.
            // ponytail: the speed potions only; the stat and grade ones (STR, DEX, ...) when their affects count
            var applyOn = (EApplyType)itemProto.Values[0];
            var (type, flag) = applyOn == EApplyType.MOV_SPEED
                ? (AFFECT_MOV_SPEED, EAffectFlags.MOVEMENT_SPEED_POTION)
                : (AFFECT_ATT_SPEED, EAffectFlags.ATTACK_SPEED_POTION);
            var (duration, value) = (itemProto.Values[1], itemProto.Values[2]);
            await drinker.UseOneAsync(item,
            [
                .. drinker.AffectsToSave().Where(a => a.Type != type || a.ApplyOn != (byte)applyOn),
                new AffectData(type, (byte)applyOn, value, (uint)flag, Math.Max(0, duration), 0)
            ]);
            drinker.AddAffect(type, applyOn, value, (uint)flag, duration, 0);
        }
        else if (itemProto.Id == GIVE_STAT_RESET_COUNT && player is PlayerEntity resetter)
        {
            // Like the original: one of the stack gives one /stat- (S2-06), in one unit with the player row: a crash
            // keeps both or neither, and a refusal (dead letter) keeps the item and gives nothing
            await resetter.UseOneAsync(item, effect: () => resetter.AddPoint(EPoint.STAT_RESET_COUNT, 1),
                undo: () => resetter.AddPoint(EPoint.STAT_RESET_COUNT, -1));
            resetter.SendPoints();
        }
        else if (itemProto.Id == _skillsOptions.SoulStoneId && player is PlayerEntity reader &&
                 reader.GetQuestInstance<GrandMasterQuest>() is { } training)
        {
            // The original's quest on 50513.use: a dialog, then the grand master read, which uses one stone up.
            // Not awaited: the dialog waits for answers this packet loop has to read (GameEventManager)
            GameEventManager.RunWithoutWaiting(training.UseSoulStoneAsync(item), _logger);
        }
        else if (itemProto.IsType(EItemType.USE) && itemProto.Subtype is Potions.USE_POTION or Potions.USE_POTION_NODELAY &&
                 player is PlayerEntity potion)
        {
            // last: subtype 0 is also what an item with a rule of its own (above, by its id) can have
            await DrinkAsync(potion, item, itemProto);
        }
    }

    /// <summary>
    /// The quick potion (values: HP, SP, -, HP %, SP %) heals at once; the normal one (HP, SP) adds to a
    /// pool the tick pays out, 7 % of the maximum a second (<see cref="PlayerEntity"/>). A potion that would heal
    /// nothing is not used up; the potion bonus counts, and a dead player drinks nothing.
    /// </summary>
    private static async Task DrinkAsync(PlayerEntity player, ItemInstance item, ItemData proto)
    {
        if (player.Dead) return;

        var v = proto.Values;
        var bonus = player.GetBonus(EApplyType.POTION_BONUS);
        var (maxHp, maxSp) = ((long)player.GetPoint(EPoint.MAX_HP), (long)player.GetPoint(EPoint.MAX_SP));
        var (hp, sp) = (0L, 0L);
        if (proto.Subtype == Potions.USE_POTION_NODELAY)
        {
            if (player.Health < maxHp) hp = Potions.Instant(v[0], bonus) + Potions.Percent(v[3], maxHp);
            if (player.Mana < maxSp) sp = Potions.Instant(v[1], bonus) + Potions.Percent(v[4], maxSp);
            if (hp <= 0 && sp <= 0) return;

            // what the potion gave, not what was there before: a refusal takes back only that, whatever happened meanwhile
            var (gaveHp, gaveSp) = (0L, 0L);
            await player.UseOneAsync(item,
                effect: () =>
                {
                    if (player.Dead) return; // died while it was written: nothing to heal
                    (gaveHp, gaveSp) = (Math.Max(0, Math.Min(maxHp, player.Health + hp) - player.Health),
                        Math.Max(0, Math.Min(maxSp, player.Mana + sp) - player.Mana));
                    player.Health += gaveHp;
                    player.Mana += gaveSp;
                },
                undo: () =>
                {
                    if (player.Dead) return;
                    player.Health = Math.Max(1, player.Health - gaveHp);
                    player.Mana = Math.Max(0, player.Mana - gaveSp);
                });
        }
        else
        {
            (hp, sp) = (Potions.Pool(v[0], bonus), Potions.Pool(v[1], bonus));
            // refused when it heals nothing, or what is still to heal already fills it
            if ((hp <= 0 && sp <= 0) || (hp > 0 && player.HpRecovery + player.Health >= maxHp) ||
                (sp > 0 && player.SpRecovery + player.Mana >= maxSp))
            {
                return;
            }

            await player.UseOneAsync(item, effect: () => player.AddRecovery(player.Dead ? 0 : hp, player.Dead ? 0 : sp),
                undo: () => player.AddRecovery(-hp, -sp));
        }

        player.SendPoints();
    }
}