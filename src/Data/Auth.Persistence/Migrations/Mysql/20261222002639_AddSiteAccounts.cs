using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class AddSiteAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "DeletionDueAt",
            table: "accounts",
            type: "datetime(6)",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "EmailConfirmed",
            table: "accounts",
            type: "tinyint(1)",
            nullable: false,
            defaultValue: true);

        migrationBuilder.CreateTable(
            name: "account_codes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                AccountId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                Purpose = table.Column<short>(type: "smallint", nullable: false),
                CodeHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                Attempts = table.Column<short>(type: "smallint", nullable: false),
                UsedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_codes", x => x.Id);
                table.ForeignKey(
                    name: "FK_account_codes_accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "account_events",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                AccountId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                Kind = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                At = table.Column<DateTime>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_events", x => x.Id);
                table.ForeignKey(
                    name: "FK_account_events_accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "email_outbox",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                Recipient = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Subject = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Body = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                NextAttemptAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                Attempts = table.Column<short>(type: "smallint", nullable: false),
                SentAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_email_outbox", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.UpdateData(
            table: "accounts",
            keyColumn: "Id",
            keyValue: new Guid("e34fd5ab-fb3b-428e-935b-7db5bd08a3e5"),
            columns: new[] { "DeletionDueAt", "EmailConfirmed" },
            values: new object[] { null, true });

        migrationBuilder.CreateIndex(
            name: "IX_account_codes_AccountId_Purpose",
            table: "account_codes",
            columns: new[] { "AccountId", "Purpose" });

        migrationBuilder.CreateIndex(
            name: "IX_account_events_AccountId_At",
            table: "account_events",
            columns: new[] { "AccountId", "At" });

        migrationBuilder.CreateIndex(
            name: "IX_email_outbox_NextAttemptAt",
            table: "email_outbox",
            column: "NextAttemptAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_codes");

        migrationBuilder.DropTable(
            name: "account_events");

        migrationBuilder.DropTable(
            name: "email_outbox");

        migrationBuilder.DropColumn(
            name: "DeletionDueAt",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "EmailConfirmed",
            table: "accounts");
    }
}
