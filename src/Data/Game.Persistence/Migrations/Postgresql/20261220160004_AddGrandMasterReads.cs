using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261220160004_AddGrandMasterReads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "GrandMasterReads",
            table: "PlayerSkills",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<int>(
            name: "GrandMasterNextReadTime",
            table: "Players",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1L,
            column: "GrandMasterNextReadTime",
            value: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "GrandMasterReads",
            table: "PlayerSkills");

        migrationBuilder.DropColumn(
            name: "GrandMasterNextReadTime",
            table: "Players");
    }
}
