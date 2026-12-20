using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219210218_HistoryUuidV7 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid>(
            name: "Id",
            table: "History",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER")
            .OldAnnotation("Sqlite:Autoincrement", true);

    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // UUIDs can't become numbers again; history is disposable, so going back clears it.
        migrationBuilder.Sql("DELETE FROM \"History\";");
        migrationBuilder.AlterColumn<long>(
            name: "Id",
            table: "History",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "TEXT")
            .Annotation("Sqlite:Autoincrement", true);
    }
}
