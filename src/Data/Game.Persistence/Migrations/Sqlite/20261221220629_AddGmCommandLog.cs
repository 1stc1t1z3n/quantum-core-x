using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Sqlite;

/// <inheritdoc />
public partial class AddGmCommandLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
            name: "gm_command_log");
    }
}
