using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261220000316_AddPlayerRandomHpSp : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "RandomHp",
            table: "Players",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.AddColumn<uint>(
            name: "RandomSp",
            table: "Players",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0u);

        // Characters made before the draw was kept get the average gain per level above 1 (40 HP, 20 SP)
        migrationBuilder.Sql("UPDATE \"Players\" SET \"RandomHp\" = (\"Level\" - 1) * 40, \"RandomSp\" = (\"Level\" - 1) * 20 WHERE \"Level\" > 1");

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1u,
            columns: new[] { "RandomHp", "RandomSp" },
            values: new object[] { 3920u, 1960u });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RandomHp",
            table: "Players");

        migrationBuilder.DropColumn(
            name: "RandomSp",
            table: "Players");
    }
}
