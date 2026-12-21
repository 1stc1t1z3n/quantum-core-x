using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Postgresql;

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
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                Kind = table.Column<short>(type: "smallint", nullable: false),
                Reason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Author = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                EndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                RevokedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                RevokedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                RevokeReason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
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
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                PlayerId = table.Column<long>(type: "bigint", nullable: false),
                PlayerName = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Command = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Arguments = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                Target = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                Result = table.Column<short>(type: "smallint", nullable: false),
                Detail = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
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
