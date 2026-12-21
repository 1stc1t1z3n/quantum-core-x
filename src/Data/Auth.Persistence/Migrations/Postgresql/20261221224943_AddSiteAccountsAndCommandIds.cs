using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Auth.Persistence.Migrations.Postgresql;

/// <inheritdoc />
public partial class _20261221224943_AddSiteAccountsAndCommandIds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "DeletionDueAt",
            table: "accounts",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "EmailConfirmed",
            table: "accounts",
            type: "boolean",
            nullable: false,
            defaultValue: true);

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

        migrationBuilder.UpdateData(
            table: "accounts",
            keyColumn: "Id",
            keyValue: new Guid("e34fd5ab-fb3b-428e-935b-7db5bd08a3e5"),
            columns: new[] { "DeletionDueAt", "EmailConfirmed" },
            values: new object[] { null, true });

        migrationBuilder.CreateIndex(
            name: "IX_account_sanctions_CommandId",
            table: "account_sanctions",
            column: "CommandId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_account_sanctions_CommandId",
            table: "account_sanctions");

        migrationBuilder.DropColumn(
            name: "DeletionDueAt",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "EmailConfirmed",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "CommandId",
            table: "account_sanctions");

        migrationBuilder.DropColumn(
            name: "RevokeCommandId",
            table: "account_sanctions");
    }
}
