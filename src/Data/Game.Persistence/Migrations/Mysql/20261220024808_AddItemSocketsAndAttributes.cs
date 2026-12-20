using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantumCore.Game.Persistence.Migrations.Mysql;

/// <inheritdoc />
public partial class _20261220024808_AddItemSocketsAndAttributes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte>(
            name: "AttrType0",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType1",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType2",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType3",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType4",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType5",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<byte>(
            name: "AttrType6",
            table: "Items",
            type: "tinyint unsigned",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue0",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue1",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue2",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue3",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue4",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue5",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<short>(
            name: "AttrValue6",
            table: "Items",
            type: "smallint",
            nullable: false,
            defaultValue: (short)0);

        migrationBuilder.AddColumn<int>(
            name: "Socket0",
            table: "Items",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Socket1",
            table: "Items",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Socket2",
            table: "Items",
            type: "int",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AttrType0",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType1",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType2",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType3",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType4",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType5",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrType6",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue0",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue1",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue2",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue3",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue4",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue5",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "AttrValue6",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "Socket0",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "Socket1",
            table: "Items");

        migrationBuilder.DropColumn(
            name: "Socket2",
            table: "Items");
    }
}
