using System.Diagnostics;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;

// ReSharper disable once CheckNamespace
namespace QuantumCore.Game;

public static class PlayerExtensions
{
    private const uint SASH_PART_BASE = 85000; // the client adds it back

    /// <summary>The sash's look (F2-04): vnum − 85000, + 1000 from 19 % (the bigger effect); 0 without a sash</summary>
    public static ushort SashPart(ItemInstance? sash) => sash is { ItemId: > SASH_PART_BASE and < SASH_PART_BASE + 1000 }
        ? (ushort)(sash.ItemId - SASH_PART_BASE + (Math.Min(sash.Sockets[0], 20) >= 19 ? 1000 : 0))
        : (ushort)0;

    public static EPlayerClass GetClass(this EPlayerClassGendered playerClass)
    {
        return playerClass switch
        {
            EPlayerClassGendered.WARRIOR_MALE => EPlayerClass.WARRIOR,
            EPlayerClassGendered.NINJA_FEMALE => EPlayerClass.NINJA,
            EPlayerClassGendered.SURA_MALE => EPlayerClass.SURA,
            EPlayerClassGendered.SHAMAN_FEMALE => EPlayerClass.SHAMAN,
            EPlayerClassGendered.WARRIOR_FEMALE => EPlayerClass.WARRIOR,
            EPlayerClassGendered.NINJA_MALE => EPlayerClass.NINJA,
            EPlayerClassGendered.SURA_FEMALE => EPlayerClass.SURA,
            EPlayerClassGendered.SHAMAN_MALE => EPlayerClass.SHAMAN,
            _ => throw new ArgumentOutOfRangeException(nameof(playerClass), playerClass, null)
        };
    }

    public static EPlayerGender GetGender(this EPlayerClassGendered playerClass)
    {
        return playerClass switch
        {
            EPlayerClassGendered.WARRIOR_MALE => EPlayerGender.MALE,
            EPlayerClassGendered.NINJA_FEMALE => EPlayerGender.FEMALE,
            EPlayerClassGendered.SURA_MALE => EPlayerGender.MALE,
            EPlayerClassGendered.SHAMAN_FEMALE => EPlayerGender.FEMALE,
            EPlayerClassGendered.WARRIOR_FEMALE => EPlayerGender.FEMALE,
            EPlayerClassGendered.NINJA_MALE => EPlayerGender.MALE,
            EPlayerClassGendered.SURA_FEMALE => EPlayerGender.FEMALE,
            EPlayerClassGendered.SHAMAN_MALE => EPlayerGender.MALE,
            _ => throw new ArgumentOutOfRangeException(nameof(playerClass), playerClass, null)
        };
    }

    extension(IPlayerEntity player)
    {
        public void SendBasicData()
        {
            var details = new CharacterDetails
            {
                Vid = player.Vid,
                Name = player.Name,
                Class = player.Player.PlayerClass,
                PositionX = player.PositionX,
                PositionY = player.PositionY,
                Empire = player.Empire,
                SkillGroup = player.Player.SkillGroup
            };
            player.Connection.Send(details);
        }

        public void SendPoints()
        {
            var points = new CharacterPoints();
            for (var i = 0; i < points.Points.Length; i++)
            {
                points.Points[i] = player.GetPoint((EPoint)i);
            }

            player.Connection.Send(points);
        }

        public void SendInventory()
        {
            foreach (var item in player.Inventory.Items)
            {
                player.SendItem(item);
            }

            player.Inventory.EquipmentWindow.Send(player);
        }

        public void SendItem(ItemInstance item)
        {
            ArgumentNullException.ThrowIfNull(item);
            Debug.Assert(item.PlayerId == player.Player.Id);

            var (window, position) = player.ToClientItemPosition(item.Window, item.Position);
            var p = new SetItem { Window = window, Position = position, ItemId = item.ItemId, Count = item.Count };
            item.Sockets.AsSpan(0, ItemInstance.SOCKET_COUNT).CopyTo(p.Sockets);
            for (var i = 0; i < ItemInstance.ATTRIBUTE_COUNT; i++)
            {
                p.Bonuses[i].BonusId = item.Attributes[i].Type;
                p.Bonuses[i].Value = item.Attributes[i].Value;
            }

            player.Connection.Send(p);
        }

        public void SendRemoveItem(WindowType window, ushort position)
        {
            var (internalWindow, internalPosition) = player.ToInternalItemPosition(window, position);
            var (clientWindow, clientPosition) = player.ToClientItemPosition(internalWindow, internalPosition);
            player.Connection.Send(new SetItem
            {
                Window = clientWindow, Position = clientPosition, ItemId = 0, Count = 0
            });
        }

        public void SendCharacter(IConnection connection)
        {
            ArgumentNullException.ThrowIfNull(connection);
            connection.Send(new SpawnCharacter
            {
                Vid = player.Vid,
                Level = 0, // players: level is sent in CharacterInfo, not here
                AiFlag = 0,
                CharacterType = EEntityType.PLAYER,
                Angle = 0,
                PositionX = player.PositionX,
                PositionY = player.PositionY,
                Class = (ushort)player.Player.PlayerClass,
                MoveSpeed = player.MovementSpeed,
                AttackSpeed = player.AttackSpeed,
                Affects = player.AffectFlags // who comes later sees the effects already on
            });
        }

        /// <summary>
        /// The look the others see (awPart), as the original's SetPart: the body and weapon costumes over the armour
        /// and the weapon, the hair costume's shape (VALUE3 of its proto, kept in <see cref="PlayerData.HairPart"/>),
        /// the sash as vnum − 85000, + 1000 from 19 % absorption (the bigger effect; socket 0, capped at 20 %)
        /// </summary>
        public ushort[] Parts()
        {
            var equipment = player.Inventory.EquipmentWindow;
            return
            [
                (ushort)((equipment.Costume ?? equipment.Body)?.ItemId ?? 0),
                (ushort)((equipment.CostumeWeapon ?? equipment.Weapon)?.ItemId ?? 0), 0,
                (ushort)player.Player.HairPart,
                SashPart(equipment.Sash)
            ];
        }

        /// <summary>sAlignment of the original's packets: a tenth of the alignment (±20000 fits a short)</summary>
        public short ShownAlignment() => (short)(player.Player.Alignment / 10);

        public void SendCharacterAdditional(IConnection connection)
        {
            ArgumentNullException.ThrowIfNull(connection);
            connection.Send(new CharacterInfo
            {
                Vid = player.Vid,
                Name = player.Player.Name,
                Empire = player.Player.Empire,
                Level = player.Player.Level,
                GuildId = player.Player.GuildId ?? 0,
                RankPoints = player.ShownAlignment(),
                Parts = player.Parts()
            });
        }

        public void SendCharacterUpdate()
        {
            var packet = new CharacterUpdate
            {
                Vid = player.Vid,
                Parts = player.Parts(),
                MoveSpeed = player.MovementSpeed,
                AttackSpeed = player.AttackSpeed,
                Affects = player.AffectFlags,
                GuildId = player.Player.GuildId ?? 0,
                RankPoints = player.ShownAlignment(),
                Level = player.Player.Level
            };

            player.Connection.Send(packet);

            foreach (var entity in player.NearbyEntities)
            {
                if (entity is IPlayerEntity p)
                {
                    p.Connection.Send(packet);
                }
            }
        }

        public void SendChatMessage(string message)
        {
            var chat = new ChatOutcoming
            {
                MessageType = ChatMessageType.NORMAL, Vid = player.Vid, Empire = player.Empire, Message = message
            };
            player.Connection.Send(chat);
        }

        public void SendChatCommand(string message)
        {
            var chat = new ChatOutcoming
            {
                MessageType = ChatMessageType.COMMAND, Vid = 0, Empire = player.Empire, Message = message
            };
            player.Connection.Send(chat);
        }

        public void SendChatInfo(string message)
        {
            var chat = new ChatOutcoming
            {
                MessageType = ChatMessageType.INFO, Vid = 0, Empire = player.Empire, Message = message
            };
            player.Connection.Send(chat);
        }

        /// <summary>The language the player reads the server's texts in (its account's)</summary>
        public Language Language => Languages.Of(player.Connection);

        /// <summary>A <see cref="Text"/> in the player's language, as a chat info line</summary>
        public void SendText(Text text)
        {
            ArgumentNullException.ThrowIfNull(text);
            player.SendChatInfo(text.Format(player.Language));
        }

        public void SendText<T0>(Text text, T0 arg0)
        {
            ArgumentNullException.ThrowIfNull(text);
            player.SendChatInfo(text.Format(player.Language, arg0));
        }

        public void SendText<T0, T1>(Text text, T0 arg0, T1 arg1)
        {
            ArgumentNullException.ThrowIfNull(text);
            player.SendChatInfo(text.Format(player.Language, arg0, arg1));
        }

        public void SendText<T0, T1, T2>(Text text, T0 arg0, T1 arg1, T2 arg2)
        {
            ArgumentNullException.ThrowIfNull(text);
            player.SendChatInfo(text.Format(player.Language, arg0, arg1, arg2));
        }

        /// <summary>A text already formatted in every language (<see cref="Text.Line()"/>): for many players</summary>
        public void SendText(in TextLine line) => player.SendChatInfo(line.For(player.Language));

        public void SendTarget()
        {
            // An empty SetTarget (vid 0) clears the target bar on the client, so always send it
            var packet = new SetTarget();
            if (player.Target is not null)
            {
                packet.TargetVid = player.Target.Vid;
                packet.Percentage = player.Target.HealthPercentage;
                packet.MinHp = (int)player.Target.Health;
                packet.MaxHp = (int)player.Target.GetPoint(EPoint.MAX_HP);
            }

            player.Connection.Send(packet);
        }
    }
}