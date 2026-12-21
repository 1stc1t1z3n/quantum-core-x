using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class _20261221100002_AddPlayerSessionNumber : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "SessionNumber",
            table: "Players",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1u,
            column: "SessionNumber",
            value: 0L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SessionNumber",
            table: "Players");
    }
}
