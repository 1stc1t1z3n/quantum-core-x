using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class AddSanctionCommandIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CommandId",
            table: "account_sanctions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "RevokeCommandId",
            table: "account_sanctions",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_account_sanctions_CommandId",
            table: "account_sanctions",
            column: "CommandId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_account_sanctions_RevokeCommandId",
            table: "account_sanctions",
            column: "RevokeCommandId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_account_sanctions_CommandId",
            table: "account_sanctions");

        migrationBuilder.DropIndex(
            name: "IX_account_sanctions_RevokeCommandId",
            table: "account_sanctions");

        migrationBuilder.DropColumn(
            name: "CommandId",
            table: "account_sanctions");

        migrationBuilder.DropColumn(
            name: "RevokeCommandId",
            table: "account_sanctions");
    }
}
