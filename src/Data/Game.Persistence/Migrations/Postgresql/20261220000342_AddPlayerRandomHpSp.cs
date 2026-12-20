using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261220000342_AddPlayerRandomHpSp : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "RandomHp",
            table: "Players",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "RandomSp",
            table: "Players",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        // Characters made before the draw was kept get the average gain per level above 1 (40 HP, 20 SP)
        migrationBuilder.Sql("UPDATE \"Players\" SET \"RandomHp\" = (\"Level\" - 1) * 40, \"RandomSp\" = (\"Level\" - 1) * 20 WHERE \"Level\" > 1");

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1L,
            columns: new[] { "RandomHp", "RandomSp" },
            values: new object[] { 3920L, 1960L });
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
