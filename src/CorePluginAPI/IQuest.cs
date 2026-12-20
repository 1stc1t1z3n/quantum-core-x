using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;

namespace QuantumCore.API;

public interface IQuest
{
    QuestState State { get; }
    IPlayerEntity Player { get; }
    void Init();
    /// <summary>
    /// Answer from the client (CG 29): above 250 is "continue" (the [NEXT] button), otherwise the index of the
    /// chosen option. Returns false, and changes nothing, if no dialog waits for it or the option does not exist.
    /// </summary>
    bool Answer(byte answer);
}