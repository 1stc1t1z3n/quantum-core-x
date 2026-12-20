using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <summary>S2-06: how many times /stat- can still take a point back (the original's stat_reset_count)</summary>
public partial class _20261220120100_AddPlayerStatResetCount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "StatResetCount",
            table: "Players",
            type: "int unsigned",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1u,
            column: "StatResetCount",
            value: 0u);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "StatResetCount",
            table: "Players");
    }
}
