namespace QuantumCore.Game.Quest;

/// <summary>
/// Marks a quest class for the <see cref="QuestManager"/>. <c>[Quest("sino_01")]</c> gives it the stable id its state
/// is saved under (QM-03): the id, not the class name, so moving or renaming the class keeps the players' progress.
/// A quest without an id (<c>[Quest]</c>) still works, but its state lives only as long as the player's session.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class QuestAttribute : Attribute
{
    public QuestAttribute()
    {
    }

    /// <param name="id">1 to 32 characters of a-z 0-9 _ . ; never changes once players have progress under it</param>
    public QuestAttribute(string id) => Id = id;

    /// <summary>The id the state is saved under; null for a quest whose state is not saved</summary>
    public string? Id { get; }

    /// <summary>
    /// Older ids of this quest. A player whose state is saved under one of them (and not yet under <see cref="Id"/>)
    /// keeps it: it moves to the id on the next save. This is how a quest is renamed.
    /// </summary>
#pragma warning disable CA1819 // an attribute argument is an array
    public string[] Aliases { get; init; } = [];
#pragma warning restore CA1819
}
