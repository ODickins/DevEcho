using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219210737_HistoryColumnOrder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // SQLite can't reorder columns, so these AlterColumn calls make EF rebuild History once with the
        // column order set in DevEchoDbContext: small, often read columns first and the raw bodies last.
        // The rebuild copies every row, so it can take a while on a large history.
        migrationBuilder.AlterColumn<DateTime>(
            name: "Timestamp",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(DateTime),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 1);

        migrationBuilder.AlterColumn<string>(
            name: "Steps",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 23);

        migrationBuilder.AlterColumn<int>(
            name: "StatusCode",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(int),
            oldType: "INTEGER")
            .Annotation("Relational:ColumnOrder", 9);

        migrationBuilder.AlterColumn<string>(
            name: "ResponseHeaders",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 22);

        migrationBuilder.AlterColumn<string>(
            name: "ResponseContentType",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 18);

        migrationBuilder.AlterColumn<bool>(
            name: "ResponseBodyTruncated",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(bool),
            oldType: "INTEGER")
            .Annotation("Relational:ColumnOrder", 20);

        migrationBuilder.AlterColumn<long>(
            name: "ResponseBodySize",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER")
            .Annotation("Relational:ColumnOrder", 19);

        migrationBuilder.AlterColumn<byte[]>(
            name: "ResponseBodyData",
            table: "History",
            type: "BLOB",
            nullable: true,
            oldClrType: typeof(byte[]),
            oldType: "BLOB",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 25);

        migrationBuilder.AlterColumn<string>(
            name: "RequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 64,
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 12);

        migrationBuilder.AlterColumn<string>(
            name: "RequestHeaders",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 21);

        migrationBuilder.AlterColumn<string>(
            name: "RequestContentType",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 15);

        migrationBuilder.AlterColumn<bool>(
            name: "RequestBodyTruncated",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(bool),
            oldType: "INTEGER")
            .Annotation("Relational:ColumnOrder", 17);

        migrationBuilder.AlterColumn<long>(
            name: "RequestBodySize",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER")
            .Annotation("Relational:ColumnOrder", 16);

        migrationBuilder.AlterColumn<byte[]>(
            name: "RequestBodyData",
            table: "History",
            type: "BLOB",
            nullable: true,
            oldClrType: typeof(byte[]),
            oldType: "BLOB",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 24);

        migrationBuilder.AlterColumn<string>(
            name: "RemoteIp",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 14);

        migrationBuilder.AlterColumn<string>(
            name: "QueryString",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 8);

        migrationBuilder.AlterColumn<string>(
            name: "Path",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 7);

        migrationBuilder.AlterColumn<string>(
            name: "ParentRequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 64,
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 13);

        migrationBuilder.AlterColumn<string>(
            name: "Method",
            table: "History",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 16)
            .Annotation("Relational:ColumnOrder", 6);

        migrationBuilder.AlterColumn<string>(
            name: "Kind",
            table: "History",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "request",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 16,
            oldDefaultValue: "request")
            .Annotation("Relational:ColumnOrder", 2);

        migrationBuilder.AlterColumn<string>(
            name: "FlowName",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 4);

        migrationBuilder.AlterColumn<Guid>(
            name: "FlowId",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 3);

        migrationBuilder.AlterColumn<string>(
            name: "Error",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 11);

        migrationBuilder.AlterColumn<double>(
            name: "DurationMs",
            table: "History",
            type: "REAL",
            nullable: false,
            oldClrType: typeof(double),
            oldType: "REAL")
            .Annotation("Relational:ColumnOrder", 10);

        migrationBuilder.AlterColumn<string>(
            name: "BranchName",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .Annotation("Relational:ColumnOrder", 5);

        migrationBuilder.AlterColumn<Guid>(
            name: "Id",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "TEXT")
            .Annotation("Relational:ColumnOrder", 0);

        migrationBuilder.CreateIndex(
            name: "IX_History_FlowId_Id",
            table: "History",
            columns: new[] { "FlowId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_History_RequestId",
            table: "History",
            column: "RequestId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_History_FlowId_Id",
            table: "History");

        migrationBuilder.DropIndex(
            name: "IX_History_RequestId",
            table: "History");

        migrationBuilder.AlterColumn<DateTime>(
            name: "Timestamp",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(DateTime),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 1);

        migrationBuilder.AlterColumn<string>(
            name: "Steps",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 23);

        migrationBuilder.AlterColumn<int>(
            name: "StatusCode",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(int),
            oldType: "INTEGER")
            .OldAnnotation("Relational:ColumnOrder", 9);

        migrationBuilder.AlterColumn<string>(
            name: "ResponseHeaders",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 22);

        migrationBuilder.AlterColumn<string>(
            name: "ResponseContentType",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 18);

        migrationBuilder.AlterColumn<bool>(
            name: "ResponseBodyTruncated",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(bool),
            oldType: "INTEGER")
            .OldAnnotation("Relational:ColumnOrder", 20);

        migrationBuilder.AlterColumn<long>(
            name: "ResponseBodySize",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER")
            .OldAnnotation("Relational:ColumnOrder", 19);

        migrationBuilder.AlterColumn<byte[]>(
            name: "ResponseBodyData",
            table: "History",
            type: "BLOB",
            nullable: true,
            oldClrType: typeof(byte[]),
            oldType: "BLOB",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 25);

        migrationBuilder.AlterColumn<string>(
            name: "RequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 64,
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 12);

        migrationBuilder.AlterColumn<string>(
            name: "RequestHeaders",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 21);

        migrationBuilder.AlterColumn<string>(
            name: "RequestContentType",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 15);

        migrationBuilder.AlterColumn<bool>(
            name: "RequestBodyTruncated",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(bool),
            oldType: "INTEGER")
            .OldAnnotation("Relational:ColumnOrder", 17);

        migrationBuilder.AlterColumn<long>(
            name: "RequestBodySize",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER")
            .OldAnnotation("Relational:ColumnOrder", 16);

        migrationBuilder.AlterColumn<byte[]>(
            name: "RequestBodyData",
            table: "History",
            type: "BLOB",
            nullable: true,
            oldClrType: typeof(byte[]),
            oldType: "BLOB",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 24);

        migrationBuilder.AlterColumn<string>(
            name: "RemoteIp",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 14);

        migrationBuilder.AlterColumn<string>(
            name: "QueryString",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 8);

        migrationBuilder.AlterColumn<string>(
            name: "Path",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 7);

        migrationBuilder.AlterColumn<string>(
            name: "ParentRequestId",
            table: "History",
            type: "TEXT",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 64,
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 13);

        migrationBuilder.AlterColumn<string>(
            name: "Method",
            table: "History",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 16)
            .OldAnnotation("Relational:ColumnOrder", 6);

        migrationBuilder.AlterColumn<string>(
            name: "Kind",
            table: "History",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "request",
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldMaxLength: 16,
            oldDefaultValue: "request")
            .OldAnnotation("Relational:ColumnOrder", 2);

        migrationBuilder.AlterColumn<string>(
            name: "FlowName",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 4);

        migrationBuilder.AlterColumn<Guid>(
            name: "FlowId",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 3);

        migrationBuilder.AlterColumn<string>(
            name: "Error",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 11);

        migrationBuilder.AlterColumn<double>(
            name: "DurationMs",
            table: "History",
            type: "REAL",
            nullable: false,
            oldClrType: typeof(double),
            oldType: "REAL")
            .OldAnnotation("Relational:ColumnOrder", 10);

        migrationBuilder.AlterColumn<string>(
            name: "BranchName",
            table: "History",
            type: "TEXT",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "TEXT",
            oldNullable: true)
            .OldAnnotation("Relational:ColumnOrder", 5);

        migrationBuilder.AlterColumn<Guid>(
            name: "Id",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "TEXT")
            .OldAnnotation("Relational:ColumnOrder", 0);
    }
}
