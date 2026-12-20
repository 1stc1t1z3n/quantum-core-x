using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261220160000_AddGrandMasterReads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "GrandMasterReads",
            table: "PlayerSkills",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.AddColumn<int>(
            name: "GrandMasterNextReadTime",
            table: "Players",
            type: "INTEGER",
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

        // SQLite's own DROP COLUMN: EF's DropColumn rebuilds the table, and the rebuild loses the lower(Name) index
        // that is SQL, not in the model (UniqueNamesIgnoreCase)
        migrationBuilder.Sql("ALTER TABLE \"Players\" DROP COLUMN \"GrandMasterNextReadTime\"");
    }
}
