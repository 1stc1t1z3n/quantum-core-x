using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class AddMovementLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ItemMovements",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                At = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                Reason = table.Column<short>(type: "smallint", nullable: false),
                OperationId = table.Column<Guid>(type: "char(36)", nullable: false),
                ItemId = table.Column<Guid>(type: "char(36)", nullable: false),
                Vnum = table.Column<uint>(type: "int unsigned", nullable: false),
                PreviousVnum = table.Column<uint>(type: "int unsigned", nullable: true),
                Count = table.Column<int>(type: "int", nullable: false),
                Events = table.Column<int>(type: "int", nullable: false),
                FromPlayerId = table.Column<uint>(type: "int unsigned", nullable: true),
                ToPlayerId = table.Column<uint>(type: "int unsigned", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ItemMovements", x => x.Id));

        migrationBuilder.CreateTable(
            name: "YangMovements",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                At = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                Reason = table.Column<short>(type: "smallint", nullable: false),
                OperationId = table.Column<Guid>(type: "char(36)", nullable: false),
                PlayerId = table.Column<uint>(type: "int unsigned", nullable: false),
                Delta = table.Column<long>(type: "bigint", nullable: false),
                BalanceAfter = table.Column<long>(type: "bigint", nullable: false),
                Events = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_YangMovements", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_ItemMovements_At", table: "ItemMovements", column: "At");
        migrationBuilder.CreateIndex(name: "IX_ItemMovements_FromPlayerId_At", table: "ItemMovements",
            columns: new[] { "FromPlayerId", "At" });
        migrationBuilder.CreateIndex(name: "IX_ItemMovements_ItemId_Id", table: "ItemMovements",
            columns: new[] { "ItemId", "Id" });
        migrationBuilder.CreateIndex(name: "IX_ItemMovements_OperationId", table: "ItemMovements",
            column: "OperationId");
        migrationBuilder.CreateIndex(name: "IX_ItemMovements_ToPlayerId_At", table: "ItemMovements",
            columns: new[] { "ToPlayerId", "At" });
        migrationBuilder.CreateIndex(name: "IX_YangMovements_At", table: "YangMovements", column: "At");
        migrationBuilder.CreateIndex(name: "IX_YangMovements_OperationId", table: "YangMovements",
            column: "OperationId");
        migrationBuilder.CreateIndex(name: "IX_YangMovements_PlayerId_At", table: "YangMovements",
            columns: new[] { "PlayerId", "At" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ItemMovements");
        migrationBuilder.DropTable(name: "YangMovements");
    }
}
