using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219223923_CapturedUploads : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CapturedUploads",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                CapturedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Bucket = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                FlowId = table.Column<Guid>(type: "TEXT", nullable: true),
                FlowName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                RequestId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                FieldName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                FileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                ContentType = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Size = table.Column<long>(type: "INTEGER", nullable: false),
                Data = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CapturedUploads", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CapturedUploads_Bucket_CapturedAt",
            table: "CapturedUploads",
            columns: new[] { "Bucket", "CapturedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_CapturedUploads_CapturedAt",
            table: "CapturedUploads",
            column: "CapturedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CapturedUploads");
    }
}
