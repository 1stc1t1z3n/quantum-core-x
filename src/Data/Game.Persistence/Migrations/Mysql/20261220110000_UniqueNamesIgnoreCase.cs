using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <summary>
/// Character and guild names unique ignoring case (see <see cref="UniqueNames"/>). A plain unique index: the
/// column's collation (utf8mb4_0900_ai_ci on MySQL, utf8mb4_general_ci on MariaDB) already ignores case, and MariaDB
/// has no functional index. The duplicates are found with that same collation (<c>=</c>), so whatever the index
/// would refuse is renamed first.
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
        // the GROUP BY materializes the derived table: MySQL refuses a subquery on the table it updates (error 1093)
        migrationBuilder.Sql("UPDATE `Players` AS p JOIN (SELECT d.`Id` FROM `Players` AS d JOIN `Players` AS o ON o.`Name` = d.`Name` AND o.`Id` < d.`Id` GROUP BY d.`Id`) AS dup ON dup.`Id` = p.`Id` SET p.`Name` = CONCAT(LEFT(p.`Name`, 24 - CHAR_LENGTH(CONCAT('~', p.`Id`))), '~', p.`Id`)");
        migrationBuilder.Sql("CREATE UNIQUE INDEX `IX_Players_Name_IgnoreCase` ON `Players` (`Name`)");
        migrationBuilder.Sql("UPDATE `Guilds` AS p JOIN (SELECT d.`Id` FROM `Guilds` AS d JOIN `Guilds` AS o ON o.`Name` = d.`Name` AND o.`Id` < d.`Id` GROUP BY d.`Id`) AS dup ON dup.`Id` = p.`Id` SET p.`Name` = CONCAT(LEFT(p.`Name`, 12 - CHAR_LENGTH(CONCAT('~', p.`Id`))), '~', p.`Id`)");
        migrationBuilder.Sql("CREATE UNIQUE INDEX `IX_Guilds_Name_IgnoreCase` ON `Guilds` (`Name`)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // the renamed duplicates keep their new names
        migrationBuilder.Sql("DROP INDEX `IX_Guilds_Name_IgnoreCase` ON `Guilds`");
        migrationBuilder.Sql("DROP INDEX `IX_Players_Name_IgnoreCase` ON `Players`");
    }
}
