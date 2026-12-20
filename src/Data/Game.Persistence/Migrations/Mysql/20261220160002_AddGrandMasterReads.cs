using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class _20261220160002_AddGrandMasterReads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "GrandMasterReads",
            table: "PlayerSkills",
            type: "int unsigned",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.AddColumn<int>(
            name: "GrandMasterNextReadTime",
            table: "Players",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1u,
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
