using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <summary>S2-06: how many times /stat- can still take a point back (the original's stat_reset_count)</summary>
public partial class _20261220120100_AddPlayerStatResetCount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "StatResetCount",
            table: "Players",
            type: "INTEGER",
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
        // SQLite's own DROP COLUMN: EF's DropColumn rebuilds the table, and the rebuild loses the lower(Name) index
        // that is SQL, not in the model (UniqueNamesIgnoreCase)
        migrationBuilder.Sql("ALTER TABLE \"Players\" DROP COLUMN \"StatResetCount\"");
    }
}
