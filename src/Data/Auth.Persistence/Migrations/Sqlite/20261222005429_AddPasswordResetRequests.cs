using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class AddPasswordResetRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ExpiresAt",
            table: "email_outbox",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "password_reset_requests",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Identifier = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Language = table.Column<string>(type: "TEXT", maxLength: 2, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_password_reset_requests", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_password_reset_requests_CreatedAt",
            table: "password_reset_requests",
            column: "CreatedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "password_reset_requests");

        migrationBuilder.DropColumn(
            name: "ExpiresAt",
            table: "email_outbox");
    }
}
