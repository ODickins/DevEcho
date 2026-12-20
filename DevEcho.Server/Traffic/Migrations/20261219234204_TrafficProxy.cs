using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Traffic.Migrations;

/// <inheritdoc />
public partial class _20261219234204_TrafficProxy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "TrafficSessions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                ConnectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                ClientIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                ClientPort = table.Column<int>(type: "INTEGER", nullable: true),
                Host = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                Port = table.Column<int>(type: "INTEGER", nullable: false),
                ServerIp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                Method = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                Url = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: true),
                HttpVersion = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                StatusCode = table.Column<int>(type: "INTEGER", nullable: true),
                ReasonPhrase = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                Upgrade = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                RequestContentType = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                ResponseContentType = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                RequestBodySize = table.Column<long>(type: "INTEGER", nullable: false),
                ResponseBodySize = table.Column<long>(type: "INTEGER", nullable: false),
                RequestBodyTruncated = table.Column<bool>(type: "INTEGER", nullable: false),
                ResponseBodyTruncated = table.Column<bool>(type: "INTEGER", nullable: false),
                BytesSent = table.Column<long>(type: "INTEGER", nullable: false),
                BytesReceived = table.Column<long>(type: "INTEGER", nullable: false),
                ConnectMs = table.Column<double>(type: "REAL", nullable: true),
                TlsMs = table.Column<double>(type: "REAL", nullable: true),
                TimeToFirstByteMs = table.Column<double>(type: "REAL", nullable: true),
                DurationMs = table.Column<double>(type: "REAL", nullable: true),
                FrameCount = table.Column<int>(type: "INTEGER", nullable: false),
                Error = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                RequestHeaders = table.Column<string>(type: "TEXT", nullable: true),
                ResponseHeaders = table.Column<string>(type: "TEXT", nullable: true),
                RequestBody = table.Column<byte[]>(type: "BLOB", nullable: true),
                ResponseBody = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TrafficSessions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TrafficSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                IncludeHosts = table.Column<string>(type: "TEXT", nullable: false),
                ExcludeHosts = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TrafficSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "TrafficFrames",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                SessionId = table.Column<Guid>(type: "TEXT", nullable: false),
                Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                At = table.Column<DateTime>(type: "TEXT", nullable: false),
                Direction = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Type = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Size = table.Column<int>(type: "INTEGER", nullable: false),
                Truncated = table.Column<bool>(type: "INTEGER", nullable: false),
                Payload = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TrafficFrames", x => x.Id);
                table.ForeignKey(
                    name: "FK_TrafficFrames_TrafficSessions_SessionId",
                    column: x => x.SessionId,
                    principalTable: "TrafficSessions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_TrafficFrames_SessionId_Sequence",
            table: "TrafficFrames",
            columns: new[] { "SessionId", "Sequence" });

        migrationBuilder.CreateIndex(
            name: "IX_TrafficSessions_ClientIp",
            table: "TrafficSessions",
            column: "ClientIp");

        migrationBuilder.CreateIndex(
            name: "IX_TrafficSessions_Host",
            table: "TrafficSessions",
            column: "Host");

        migrationBuilder.CreateIndex(
            name: "IX_TrafficSessions_ServerIp",
            table: "TrafficSessions",
            column: "ServerIp");

        migrationBuilder.CreateIndex(
            name: "IX_TrafficSessions_StartedAt",
            table: "TrafficSessions",
            column: "StartedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "TrafficFrames");

        migrationBuilder.DropTable(
            name: "TrafficSettings");

        migrationBuilder.DropTable(
            name: "TrafficSessions");
    }
}
