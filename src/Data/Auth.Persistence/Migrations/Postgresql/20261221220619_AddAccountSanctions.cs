using System;
using Microsoft.EntityFrameworkCore.Migrations;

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

        migrationBuilder.CreateIndex(
            name: "IX_account_sanctions_AccountId",
            table: "account_sanctions",
            column: "AccountId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_sanctions");
    }
}
