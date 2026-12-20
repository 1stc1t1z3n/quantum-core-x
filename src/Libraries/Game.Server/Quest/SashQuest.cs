using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.Quest;

/// <summary>The sash NPC (F2-04): asks which window and opens it (the original's quest calls pc.open_sash)</summary>
[Quest]
public class SashQuest : Quest
{
    /// <summary>The NPC of the sash windows in the Ulthar data</summary>
    internal const uint SASH_NPC = 20406;

    public SashQuest(QuestState state, IPlayerEntity player) : base(state, player)
    {
    }

    public override void Init() => RegisterNpcClickEvent("Sash", SASH_NPC, TalkAsync);

    private async Task TalkAsync(IPlayerEntity player, uint npcVid)
    {
        Text("I can combine two sashes of the same grade into a better one,");
        Text("or have a sash absorb the bonuses of a weapon or a body armour.");
        var choice = await ChoiceAsync(false, "Combine sashes", "Absorb bonuses", "Close");
        Done(true);
        if (choice is 0 or 1 && player is PlayerEntity p && p.Map?.GetEntity(npcVid) is { } npc)
        {
            p.SashWindow.Open(p, npc, combination: choice == 0);
        }
    }
}
