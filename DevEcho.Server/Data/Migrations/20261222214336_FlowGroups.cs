using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261222214336_FlowGroups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FlowGroups",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, collation: "NOCASE"),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FlowGroups", x => x.Id);
            });

        // By hand, because AddForeignKey rebuilds the Flows table in several transactions: a stop halfway would leave
        // a database that can't start again. SQLite takes the reference with the column, in one transaction.
        migrationBuilder.Sql("""
            ALTER TABLE "Flows" ADD COLUMN "GroupId" TEXT NULL
                CONSTRAINT "FK_Flows_FlowGroups_GroupId" REFERENCES "FlowGroups" ("Id") ON DELETE SET NULL;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_Flows_GroupId",
            table: "Flows",
            column: "GroupId");

        migrationBuilder.CreateIndex(
            name: "IX_FlowGroups_Name",
            table: "FlowGroups",
            column: "Name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Flows_FlowGroups_GroupId",
            table: "Flows");

        migrationBuilder.DropTable(
            name: "FlowGroups");

        migrationBuilder.DropIndex(
            name: "IX_Flows_GroupId",
            table: "Flows");

        migrationBuilder.DropColumn(
            name: "GroupId",
            table: "Flows");
    }
}
