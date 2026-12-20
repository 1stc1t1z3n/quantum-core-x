using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <summary>
/// Character and guild names unique ignoring case (see <see cref="UniqueNames"/>): an index on lower(Name), as
/// PostgreSQL compares with case.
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
        migrationBuilder.Sql("UPDATE \"Players\" AS p SET \"Name\" = left(p.\"Name\", 24 - length('~' || p.\"Id\")) || '~' || p.\"Id\" WHERE EXISTS (SELECT 1 FROM \"Players\" AS o WHERE lower(o.\"Name\") = lower(p.\"Name\") AND o.\"Id\" < p.\"Id\")");
        migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_Players_Name_IgnoreCase\" ON \"Players\" (lower(\"Name\"))");
        migrationBuilder.Sql("UPDATE \"Guilds\" AS p SET \"Name\" = left(p.\"Name\", 12 - length('~' || p.\"Id\")) || '~' || p.\"Id\" WHERE EXISTS (SELECT 1 FROM \"Guilds\" AS o WHERE lower(o.\"Name\") = lower(p.\"Name\") AND o.\"Id\" < p.\"Id\")");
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
