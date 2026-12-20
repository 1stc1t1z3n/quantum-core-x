using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Quest;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

/// <summary>
/// The soul stone (50513), as the original's quest training_grandmaster_skill: the player picks one of the group's
/// skills at grand master, confirms, and reads it (<see cref="PlayerSkills.ReadGrandMaster"/>). The stone is used
/// up whether the read works or not; one wait of 8 to 12 hours for every skill, skipped once by
/// AFFECT_SKILL_NO_BOOK_DELAY (the exorcism scroll), which the read then uses up.
/// </summary>
[Quest]
public class GrandMasterQuest : Quest
{
    public GrandMasterQuest(QuestState state, IPlayerEntity player) : base(state, player)
    {
    }

    public override void Init()
    {
    }

    /// <summary>
    /// The dialog and the read. Started by ItemUseHandler without waiting for it (the answers come in on the same
    /// packet loop); everything is checked again after the last answer, as the player had time to change things.
    /// </summary>
    internal async Task UseSoulStoneAsync(ItemInstance stone)
    {
        if (Player is not PlayerEntity player || player.Skills is not PlayerSkills skills ||
            player.CurrentQuest is not null)
        {
            return;
        }

        if (!skills.HasSkillGroup)
        {
            Text("You have to choose a skill group before training with a soul stone.");
            Done();
            return;
        }

        if (Waiting(player) && !player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY))
        {
            Text("Your mind is not ready yet. Wait before training with a soul stone again.");
            Done();
            return;
        }

        var trainable = skills.GrandMasterSkills();
        if (trainable.Count == 0)
        {
            Text("None of your skills is at grand master: there is nothing to train.");
            Done();
            return;
        }

        Text("Which skill do you want to train?");
        var choice = await ChoiceAsync(false, [.. trainable.Select(Name), "Cancel"]);
        if (choice >= trainable.Count)
        {
            Done(true);
            return;
        }

        var skillId = trainable[choice];
        var level = skills[skillId]!.Level;
        var cost = Alignment.Cost(player, level);
        if (cost is null)
        {
            Text("Your alignment is too low to train this skill.");
            Done();
            return;
        }

        Text($"{Name(skillId)}, grade {level - ESkillLevel.GRAND_MASTER_G1 + 1}.");
        Text($"It costs {cost.Value.Need} alignment if it works, less if it fails.");
        if (cost.Value.Doubled) Text("Your alignment is negative: the cost is doubled.");
        else if (cost.Value.Confirm) Text("Your alignment is lower than the cost: it will go negative.");
        Text("The soul stone is used up, whether the training works or not.");
        if (await ChoiceAsync(false, "Train", "Cancel") != 0)
        {
            Done(true);
            return;
        }

        if (cost.Value.Confirm)
        {
            // as the original: the player types the word, compared without spaces and case; anything else ends it
            Text($"Type \"{Alignment.ConfirmWord}\" to go on.");
            if (!Alignment.Confirms(await InputAsync()))
            {
                Done(true);
                return;
            }
        }

        // The answers took time: the stone, the skill, the wait and the alignment's cost (kills, play time, /set)
        // are checked again before anything changes
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var waiting = Waiting(player, now);
        if (!Usable(player, stone) || skills[skillId]?.Level != level || !skills.GrandMasterSkills().Contains(skillId) ||
            (waiting && !player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY)) ||
            Alignment.Cost(player, level) != cost)
        {
            Text("You cannot train with this soul stone now.");
            Done();
            return;
        }

        // One stone, the read (the skill row, the wait) and the affects it uses up in one unit (#181): a crash keeps
        // all or none, and if the database refuses (dead letter) the stone and the affects stay and nothing is read
        uint[] usedUp =
        [
            .. waiting ? [PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY] : Array.Empty<uint>(),
            .. player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS) ? [PlayerSkills.AFFECT_SKILL_BOOK_BONUS] : Array.Empty<uint>(),
        ];
        var skill = (Skill)skills[skillId]!;
        var before = (skill.Level, skill.MasterType, skill.ReadsRequired, skill.NextReadTime, skill.GrandMasterReads,
            player.Player.GrandMasterNextReadTime);
        var up = false;
        var charged = 0;
        try
        {
            await player.UseOneAsync(stone,
                usedUp.Length == 0 ? null : [.. player.AffectsToSave().Where(x => !usedUp.Contains(x.Type))],
                () =>
                {
                    player.Player.GrandMasterNextReadTime = (int)now + player.Random.Next(8, 13) * 3600;
                    up = skills.ReadGrandMaster(skillId, now);
                    charged = Alignment.Charge(player, cost.Value.Need, up);
                    player.SaveSkill(skill);
                },
                () =>
                {
                    (skill.Level, skill.MasterType, skill.ReadsRequired, skill.NextReadTime, skill.GrandMasterReads,
                        player.Player.GrandMasterNextReadTime) = before;
                    player.AddAlignment(-charged); // within the limits before the charge: back exactly
                });
        }
        catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
        {
            Done(true); // the client's dialog closes; the refusal itself is logged by RunWithoutWaiting
            throw;
        }

        foreach (var type in usedUp) player.RemoveAffects(type); // already saved without them, with the stone

        if (up)
        {
            Text(skills[skillId]!.Level == ESkillLevel.PERFECT_MASTER_P
                ? $"{Name(skillId)} has reached perfect master."
                : $"The training worked: {Name(skillId)} is now grade {skills[skillId]!.Level - ESkillLevel.GRAND_MASTER_G1 + 1}.");
        }
        else
        {
            Text("The training failed. Your mind is not ready yet: try again later.");
        }

        Done();
    }

    private static bool Waiting(PlayerEntity player, long? now = null) =>
        (now ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()) < player.Player.GrandMasterNextReadTime;

    // still this stone, in the bag, not held (expired or in the sash window), as TakeItemAsync checks
    private static bool Usable(PlayerEntity player, ItemInstance stone) =>
        stone.Count > 0 && stone.Window == WindowType.INVENTORY && stone.Position < player.Inventory.Size &&
        ReferenceEquals(player.Inventory.GetItem((ushort)stone.Position), stone) && !player.IsHeld(stone);

    // the original shows the locale's skill names; the skill_proto names are Korean, so the enum's, in words
    private static string Name(ESkill skillId) => string.Join(' ',
        skillId.ToString().Split('_').Select(w => w[0] + w[1..].ToLowerInvariant()));

    /// <summary>
    /// The original's alignment cost and refusal (training_grandmaster_skill.quest), in the quest's units: the
    /// player's internal alignment / 10 (pc.get_real_alignment), charged × 10 (pc.change_alignment). With
    /// need = 1000 + 500 × (level − 30):
    /// <list type="bullet">
    /// <item>refused when alignment &lt; −19000 + need; need doubled when the alignment is negative;</item>
    /// <item>from 0 to need the player types <see cref="ConfirmWord"/> first;</item>
    /// <item>a success costs need, a failure number(need / 3, need / 2).</item>
    /// </list>
    /// </summary>
    internal static class Alignment
    {
        /// <summary>The original's answer (its English locale), compared as it does: no spaces, any case</summary>
        public const string ConfirmWord = "train";

        /// <returns>null: refused (too low)</returns>
        public static (int Need, bool Doubled, bool Confirm)? Cost(PlayerEntity player, ESkillLevel level)
        {
            var alignment = player.Alignment / 10;
            var need = 1000 + 500 * ((int)level - 30);
            if (alignment < -19000 + need) return null;
            return alignment < 0 ? (need * 2, true, false) : (need, false, alignment < need);
        }

        public static bool Confirms(string typed) =>
            string.Concat(typed.Where(c => !char.IsWhiteSpace(c))).Equals(ConfirmWord, StringComparison.OrdinalIgnoreCase);

        /// <summary>In the stone's write unit (UseOneAsync's effect): must not throw</summary>
        /// <returns>what the alignment changed by (internal units, clamped), for the undo</returns>
        public static int Charge(PlayerEntity player, int need, bool success)
        {
            var before = player.Alignment;
            player.AddAlignment(-10 * (success ? need : player.Random.Next(need / 3, need / 2 + 1)));
            return player.Alignment - before;
        }
    }
}
