using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219162136_InitialCreate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Flows",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                Method = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                PathTemplate = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                Priority = table.Column<int>(type: "INTEGER", nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Flows", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "History",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Timestamp = table.Column<DateTime>(type: "TEXT", nullable: false),
                FlowId = table.Column<Guid>(type: "TEXT", nullable: true),
                FlowName = table.Column<string>(type: "TEXT", nullable: true),
                BranchName = table.Column<string>(type: "TEXT", nullable: true),
                Method = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Path = table.Column<string>(type: "TEXT", nullable: false),
                QueryString = table.Column<string>(type: "TEXT", nullable: true),
                RemoteIp = table.Column<string>(type: "TEXT", nullable: true),
                RequestHeaders = table.Column<string>(type: "TEXT", nullable: false),
                RequestBody = table.Column<string>(type: "TEXT", nullable: true),
                RequestBodyTruncated = table.Column<bool>(type: "INTEGER", nullable: false),
                StatusCode = table.Column<int>(type: "INTEGER", nullable: false),
                ResponseHeaders = table.Column<string>(type: "TEXT", nullable: false),
                ResponseBody = table.Column<string>(type: "TEXT", nullable: true),
                ResponseBodyTruncated = table.Column<bool>(type: "INTEGER", nullable: false),
                DurationMs = table.Column<double>(type: "REAL", nullable: false),
                Error = table.Column<string>(type: "TEXT", nullable: true),
                Steps = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_History", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FlowBranches",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                FlowId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                IsCatchAll = table.Column<bool>(type: "INTEGER", nullable: false),
                Conditions = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FlowBranches", x => x.Id);
                table.ForeignKey(
                    name: "FK_FlowBranches_Flows_FlowId",
                    column: x => x.FlowId,
                    principalTable: "Flows",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "FlowProcessors",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                BranchId = table.Column<Guid>(type: "TEXT", nullable: false),
                Order = table.Column<int>(type: "INTEGER", nullable: false),
                Type = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Settings = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FlowProcessors", x => x.Id);
                table.ForeignKey(
                    name: "FK_FlowProcessors_FlowBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FlowBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FlowBranches_FlowId_Order",
            table: "FlowBranches",
            columns: new[] { "FlowId", "Order" });

        migrationBuilder.CreateIndex(
            name: "IX_FlowProcessors_BranchId_Order",
            table: "FlowProcessors",
            columns: new[] { "BranchId", "Order" });

        migrationBuilder.CreateIndex(
            name: "IX_History_FlowId_Timestamp",
            table: "History",
            columns: new[] { "FlowId", "Timestamp" });

        migrationBuilder.CreateIndex(
            name: "IX_History_Timestamp",
            table: "History",
            column: "Timestamp");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FlowProcessors");

        migrationBuilder.DropTable(
            name: "History");

        migrationBuilder.DropTable(
            name: "FlowBranches");

        migrationBuilder.DropTable(
            name: "Flows");
    }
}
