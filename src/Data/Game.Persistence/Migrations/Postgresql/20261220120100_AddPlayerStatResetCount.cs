using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <summary>S2-06: how many times /stat- can still take a point back (the original's stat_reset_count)</summary>
public partial class _20261220120100_AddPlayerStatResetCount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "StatResetCount",
            table: "Players",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1L,
            column: "StatResetCount",
            value: 0L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "StatResetCount",
            table: "Players");
    }
}
