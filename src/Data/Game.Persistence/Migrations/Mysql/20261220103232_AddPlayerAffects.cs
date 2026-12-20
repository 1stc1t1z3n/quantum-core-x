using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class _20261220103232_AddPlayerAffects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PlayerAffects",
            columns: table => new
            {
                PlayerId = table.Column<uint>(type: "int unsigned", nullable: false),
                Type = table.Column<uint>(type: "int unsigned", nullable: false),
                ApplyOn = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                Value = table.Column<int>(type: "int", nullable: false),
                Flag = table.Column<uint>(type: "int unsigned", nullable: false),
                Duration = table.Column<int>(type: "int", nullable: false),
                SpCost = table.Column<int>(type: "int", nullable: false)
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
            })
            .Annotation("MySql:CharSet", "utf8mb4");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PlayerAffects");
    }
}
