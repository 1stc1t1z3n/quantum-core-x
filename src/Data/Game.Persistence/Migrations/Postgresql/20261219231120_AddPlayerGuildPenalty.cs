using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261219231120_AddPlayerGuildPenalty : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "GuildDisbandedAt",
            table: "Players",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "GuildWithdrawnAt",
            table: "Players",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.UpdateData(
            table: "Players",
            keyColumn: "Id",
            keyValue: 1L,
            columns: new[] { "GuildDisbandedAt", "GuildWithdrawnAt" },
            values: new object[] { null, null });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "GuildDisbandedAt",
            table: "Players");

        migrationBuilder.DropColumn(
            name: "GuildWithdrawnAt",
            table: "Players");
    }
}
