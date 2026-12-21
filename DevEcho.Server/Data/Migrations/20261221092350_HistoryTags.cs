using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261221092350_HistoryTags : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "HistoryTags",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                HistoryId = table.Column<Guid>(type: "TEXT", nullable: false),
                Tag = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false, collation: "NOCASE")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HistoryTags", x => x.Id);
                table.ForeignKey(
                    name: "FK_HistoryTags_History_HistoryId",
                    column: x => x.HistoryId,
                    principalTable: "History",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_HistoryTags_HistoryId",
            table: "HistoryTags",
            column: "HistoryId");

        migrationBuilder.CreateIndex(
            name: "IX_HistoryTags_Tag_HistoryId",
            table: "HistoryTags",
            columns: new[] { "Tag", "HistoryId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "HistoryTags");
    }
}
