using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Mail.Migrations;

/// <inheritdoc />
public partial class _20261222110917_PostedMessages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "InboxPostedMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ReceivedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                Channel = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Title = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                From = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                To = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                Source = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Broker = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                RequestId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                FlowId = table.Column<Guid>(type: "TEXT", nullable: true),
                FlowName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                Size = table.Column<long>(type: "INTEGER", nullable: false),
                Details = table.Column<string>(type: "TEXT", nullable: true),
                Body = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InboxPostedMessages", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_InboxPostedMessages_Channel",
            table: "InboxPostedMessages",
            column: "Channel");

        migrationBuilder.CreateIndex(
            name: "IX_InboxPostedMessages_IsRead",
            table: "InboxPostedMessages",
            column: "IsRead");

        migrationBuilder.CreateIndex(
            name: "IX_InboxPostedMessages_ReceivedAt",
            table: "InboxPostedMessages",
            column: "ReceivedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "InboxPostedMessages");
    }
}
