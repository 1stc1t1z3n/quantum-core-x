using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261221203401_AddPlayerQuests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlayerQuests",
            columns: table => new
            {
                PlayerId = table.Column<long>(type: "bigint", nullable: false),
                QuestId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerQuests", x => new { x.PlayerId, x.QuestId });
                table.ForeignKey(
                    name: "FK_PlayerQuests_Players_PlayerId",
                    column: x => x.PlayerId,
                    principalTable: "Players",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlayerQuestFlags",
            columns: table => new
            {
                PlayerId = table.Column<long>(type: "bigint", nullable: false),
                QuestId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Value = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerQuestFlags", x => new { x.PlayerId, x.QuestId, x.Name });
                table.ForeignKey(
                    name: "FK_PlayerQuestFlags_PlayerQuests_PlayerId_QuestId",
                    columns: x => new { x.PlayerId, x.QuestId },
                    principalTable: "PlayerQuests",
                    principalColumns: new[] { "PlayerId", "QuestId" },
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PlayerQuestFlags");

        migrationBuilder.DropTable(
            name: "PlayerQuests");
    }
}
