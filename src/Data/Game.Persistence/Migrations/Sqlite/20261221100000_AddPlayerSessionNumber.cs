using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class _20261221100000_AddPlayerSessionNumber : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "SessionNumber",
            table: "Players",
            type: "INTEGER",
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
        // SQLite's own DROP COLUMN: EF's DropColumn rebuilds the table, and the rebuild loses the lower(Name) index
        // that is SQL, not in the model (UniqueNamesIgnoreCase)
        migrationBuilder.Sql("ALTER TABLE \"Players\" DROP COLUMN \"SessionNumber\"");
    }
}
