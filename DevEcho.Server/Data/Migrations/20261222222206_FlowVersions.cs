using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261222222206_FlowVersions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FlowVersions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                FlowId = table.Column<Guid>(type: "TEXT", nullable: false),
                ReplacedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                ReplacedBy = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Summary = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Size = table.Column<long>(type: "INTEGER", nullable: false),
                Content = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FlowVersions", x => x.Id);
                table.ForeignKey(
                    name: "FK_FlowVersions_Flows_FlowId",
                    column: x => x.FlowId,
                    principalTable: "Flows",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FlowVersions_FlowId_Id",
            table: "FlowVersions",
            columns: new[] { "FlowId", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FlowVersions");
    }
}
