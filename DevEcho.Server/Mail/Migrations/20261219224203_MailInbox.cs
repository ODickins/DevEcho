using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Mail.Migrations;

/// <inheritdoc />
public partial class _20261219224203_MailInbox : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "InboxMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ReceivedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                From = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                To = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                Cc = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                Recipients = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                EnvelopeFrom = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Subject = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                MessageId = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Source = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Size = table.Column<long>(type: "INTEGER", nullable: false),
                HasHtml = table.Column<bool>(type: "INTEGER", nullable: false),
                AttachmentCount = table.Column<int>(type: "INTEGER", nullable: false),
                TextBody = table.Column<string>(type: "TEXT", nullable: true),
                HtmlBody = table.Column<string>(type: "TEXT", nullable: true),
                Raw = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InboxMessages", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_InboxMessages_IsRead",
            table: "InboxMessages",
            column: "IsRead");

        migrationBuilder.CreateIndex(
            name: "IX_InboxMessages_ReceivedAt",
            table: "InboxMessages",
            column: "ReceivedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "InboxMessages");
    }
}
