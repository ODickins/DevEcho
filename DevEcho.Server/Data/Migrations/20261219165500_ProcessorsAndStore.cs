using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219165500_ProcessorsAndStore : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Kind",
            table: "History",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "request");

        migrationBuilder.AddColumn<string>(
            name: "ParentRequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsDraft",
            table: "FlowBranches",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "Files",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                FileName = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                Size = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Files", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StoreEntries",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Scope = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                StoreName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Key = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                Data = table.Column<string>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoreEntries", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_History_ParentRequestId",
            table: "History",
            column: "ParentRequestId");

        migrationBuilder.CreateIndex(
            name: "IX_StoreEntries_ExpiresAt",
            table: "StoreEntries",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_StoreEntries_Scope_StoreName_Key",
            table: "StoreEntries",
            columns: new[] { "Scope", "StoreName", "Key" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Files");

        migrationBuilder.DropTable(
            name: "StoreEntries");

        migrationBuilder.DropIndex(
            name: "IX_History_ParentRequestId",
            table: "History");

        migrationBuilder.DropColumn(
            name: "Kind",
            table: "History");

        migrationBuilder.DropColumn(
            name: "ParentRequestId",
            table: "History");

        migrationBuilder.DropColumn(
            name: "RequestId",
            table: "History");

        migrationBuilder.DropColumn(
            name: "IsDraft",
            table: "FlowBranches");
    }
}
