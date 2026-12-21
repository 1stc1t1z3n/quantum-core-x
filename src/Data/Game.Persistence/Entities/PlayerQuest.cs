using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>
/// The state of one quest of one player (QM-03), under the quest's stable id. Written through the write-behind queue
/// (<see cref="WriteBehindQueue.SaveQuestState"/>), one row per player and quest, with its flags in
/// <see cref="PlayerQuestFlag"/>. It goes with the character: deleting the character deletes it. A row whose quest no
/// longer exists is left alone.
/// </summary>
public class PlayerQuest
{
    public const int MaxIdLength = 32;
    public const int MaxNameLength = 32;

    public uint PlayerId { get; set; }
    public Player Player { get; set; } = null!;
    public string QuestId { get; set; } = "";

    /// <summary>The state name; "" when the quest only has flags</summary>
    public string State { get; set; } = "";

    public ICollection<PlayerQuestFlag> Flags { get; set; } = new List<PlayerQuestFlag>();

    internal static void Configure(EntityTypeBuilder<PlayerQuest> builder, DatabaseFacade database)
    {
        builder.HasKey(x => new { x.PlayerId, x.QuestId });
        builder.Property(x => x.QuestId).HasMaxLength(MaxIdLength);
        builder.Property(x => x.State).HasMaxLength(MaxNameLength);
        builder.HasMany(x => x.Flags).WithOne(x => x.Quest)
            .HasForeignKey(x => new { x.PlayerId, x.QuestId }).OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Cascade);
    }
}

/// <summary>One flag of a <see cref="PlayerQuest"/>; a flag at 0 has no row</summary>
public class PlayerQuestFlag
{
    public uint PlayerId { get; set; }
    public string QuestId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public PlayerQuest Quest { get; set; } = null!;

    internal static void Configure(EntityTypeBuilder<PlayerQuestFlag> builder, DatabaseFacade database)
    {
        builder.HasKey(x => new { x.PlayerId, x.QuestId, x.Name });
        builder.Property(x => x.QuestId).HasMaxLength(PlayerQuest.MaxIdLength);
        builder.Property(x => x.Name).HasMaxLength(PlayerQuest.MaxNameLength);
    }
}
