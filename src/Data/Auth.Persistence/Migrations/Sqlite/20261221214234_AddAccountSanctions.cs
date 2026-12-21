using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class AddAccountSanctions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_sanctions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                Kind = table.Column<short>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                Author = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                StartsAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                EndsAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                RevokedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                RevokedBy = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                RevokeReason = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_sanctions", x => x.Id);
                table.ForeignKey(
                    name: "FK_account_sanctions_accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "gm_command_log",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                OccurredAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                PlayerId = table.Column<uint>(type: "INTEGER", nullable: false),
                PlayerName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Command = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Arguments = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                Target = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Result = table.Column<short>(type: "INTEGER", nullable: false),
                Detail = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_gm_command_log", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_sanctions_AccountId",
            table: "account_sanctions",
            column: "AccountId");

        migrationBuilder.CreateIndex(
            name: "IX_gm_command_log_OccurredAt",
            table: "gm_command_log",
            column: "OccurredAt");

        migrationBuilder.CreateIndex(
            name: "IX_gm_command_log_PlayerId",
            table: "gm_command_log",
            column: "PlayerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_sanctions");

        migrationBuilder.DropTable(
            name: "gm_command_log");
    }
}
