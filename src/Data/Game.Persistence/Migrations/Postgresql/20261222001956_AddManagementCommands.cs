using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class AddManagementCommands : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "management_commands",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                AuthorId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                AuthorName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Permission = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Channel = table.Column<int>(type: "integer", nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                AuditSeq = table.Column<long>(type: "bigint", nullable: false),
                AuditHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                Owner = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                State = table.Column<short>(type: "smallint", nullable: false),
                Detail = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_management_commands", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_management_commands_AuthorId_Type_CreatedAt",
            table: "management_commands",
            columns: new[] { "AuthorId", "Type", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_management_commands_CreatedAt",
            table: "management_commands",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_management_commands_State_Owner",
            table: "management_commands",
            columns: new[] { "State", "Owner" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "management_commands");
    }
}
