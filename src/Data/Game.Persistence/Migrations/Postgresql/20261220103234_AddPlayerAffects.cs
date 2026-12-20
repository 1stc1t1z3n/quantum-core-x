using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261220103234_AddPlayerAffects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlayerAffects",
            columns: table => new
            {
                PlayerId = table.Column<long>(type: "bigint", nullable: false),
                Type = table.Column<long>(type: "bigint", nullable: false),
                ApplyOn = table.Column<byte>(type: "smallint", nullable: false),
                Value = table.Column<int>(type: "integer", nullable: false),
                Flag = table.Column<long>(type: "bigint", nullable: false),
                Duration = table.Column<int>(type: "integer", nullable: false),
                SpCost = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlayerAffects", x => new { x.PlayerId, x.Type, x.ApplyOn });
                table.ForeignKey(
                    name: "FK_PlayerAffects_Players_PlayerId",
                    column: x => x.PlayerId,
                    principalTable: "Players",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PlayerAffects");
    }
}
