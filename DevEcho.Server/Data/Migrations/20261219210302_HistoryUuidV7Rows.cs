using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219210302_HistoryUuidV7Rows : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing rows kept their old number. Turn each into a UUIDv7 built from the row's own
        // timestamp (first 48 bits, milliseconds) and old number (last bits), so ids stay unique
        // and still sort in arrival order. EF stores Guids in SQLite as upper-case text.
        migrationBuilder.Sql("""
            UPDATE "History"
            SET "Id" = upper(printf('%08x-%04x-7000-%04x-%012x',
                (CAST((julianday("Timestamp") - 2440587.5) * 86400000 AS INTEGER) >> 16) & 4294967295,
                CAST((julianday("Timestamp") - 2440587.5) * 86400000 AS INTEGER) & 65535,
                32768 | ((CAST("Id" AS INTEGER) >> 48) & 16383),
                CAST("Id" AS INTEGER) & 281474976710655))
            WHERE "Id" NOT LIKE '%-%';
            """);

    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {

    }
}
