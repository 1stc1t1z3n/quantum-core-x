using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class AddPasswordResetRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ExpiresAt",
            table: "email_outbox",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "password_reset_requests",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Identifier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
