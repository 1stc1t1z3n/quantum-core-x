using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <summary>
/// Character and guild names unique ignoring case (see <see cref="UniqueNames"/>): an index on lower(Name), as
/// SQLite compares with BINARY (case matters).
/// Names that already differ only in case would break the index, so first the lowest id keeps the name and the
/// others become <c>{name}~{id}</c> (<see cref="UniqueNames.Renamed"/>); the host logs them before migrating
/// (<see cref="UniqueNames.LogNamesTheMigrationRenamesAsync"/>). The model does not change: EF has no portable
/// lower() index, so it is SQL.
/// </summary>
public partial class _20261220110000_UniqueNamesIgnoreCase : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("UPDATE \"Players\" SET \"Name\" = substr(\"Name\", 1, 24 - length('~' || \"Id\")) || '~' || \"Id\" WHERE EXISTS (SELECT 1 FROM \"Players\" AS o WHERE lower(o.\"Name\") = lower(\"Players\".\"Name\") AND o.\"Id\" < \"Players\".\"Id\")");
        migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_Players_Name_IgnoreCase\" ON \"Players\" (lower(\"Name\"))");
        migrationBuilder.Sql("UPDATE \"Guilds\" SET \"Name\" = substr(\"Name\", 1, 12 - length('~' || \"Id\")) || '~' || \"Id\" WHERE EXISTS (SELECT 1 FROM \"Guilds\" AS o WHERE lower(o.\"Name\") = lower(\"Guilds\".\"Name\") AND o.\"Id\" < \"Guilds\".\"Id\")");
        migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_Guilds_Name_IgnoreCase\" ON \"Guilds\" (lower(\"Name\"))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // the renamed duplicates keep their new names
        migrationBuilder.Sql("DROP INDEX \"IX_Guilds_Name_IgnoreCase\"");
        migrationBuilder.Sql("DROP INDEX \"IX_Players_Name_IgnoreCase\"");
    }
}
