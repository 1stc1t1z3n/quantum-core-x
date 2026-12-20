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
        if (!Alignment.Allows(player, level))
        {
            Text("Your alignment is too low to train this skill.");
            Done();
            return;
        }

        Text($"{Name(skillId)}, grade {level - ESkillLevel.GRAND_MASTER_G1 + 1}.");
        Text("The soul stone is used up, whether the training works or not.");
        if (await ChoiceAsync(false, "Train", "Cancel") != 0)
        {
            Done(true);
            return;
        }

        // The answers took time: the stone, the skill and the wait are checked again before anything changes
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var waiting = Waiting(player, now);
        if (!Usable(player, stone) || skills[skillId]?.Level != level || !skills.GrandMasterSkills().Contains(skillId) ||
            (waiting && !player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY)))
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
        try
        {
            await player.UseOneAsync(stone,
                usedUp.Length == 0 ? null : [.. player.AffectsToSave().Where(x => !usedUp.Contains(x.Type))],
                () =>
                {
                    player.Player.GrandMasterNextReadTime = (int)now + player.Random.Next(8, 13) * 3600;
                    up = skills.ReadGrandMaster(skillId, now);
                    Alignment.Charge(player, level, up);
                    player.SaveSkill(skill);
                },
                () => (skill.Level, skill.MasterType, skill.ReadsRequired, skill.NextReadTime, skill.GrandMasterReads,
                    player.Player.GrandMasterNextReadTime) = before);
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
    /// ponytail: the original's alignment cost and refusal (training_grandmaster_skill.quest), here as no-ops until
    /// the server has the alignment (feat/alinhamento: IPlayerEntity.Alignment, internal units ±200000, and
    /// AddAlignment). Then, in the quest's units (internal / 10), with need = 1000 + 500 × (level − 30):
    /// <list type="bullet">
    /// <item>refused when alignment &lt; −19000 + need; need doubled when the alignment is negative;</item>
    /// <item>a success costs need (AddAlignment(−need × 10)), a failure Random(need / 3, need / 2) of it;</item>
    /// <item>from 0 to need the original also asks the player to type a confirmation (a Quest input, with this).</item>
    /// </list>
    /// The only place the read touches the alignment. Charge runs in the stone's write unit (UseOneAsync's effect):
    /// once it changes the alignment, the undo there has to give it back, and it must not throw.
    /// </summary>
    private static class Alignment
    {
        public static bool Allows(PlayerEntity player, ESkillLevel level) => true;

        public static void Charge(PlayerEntity player, ESkillLevel level, bool success)
        {
        }
    }
}
