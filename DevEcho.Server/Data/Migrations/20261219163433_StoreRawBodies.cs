using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261219163433_StoreRawBodies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // History bodies move from UTF-8 text to raw bytes plus content type and full size.
        foreach (var part in new[] { "Request", "Response" })
        {
            migrationBuilder.AddColumn<byte[]>(name: $"{part}BodyData", table: "History", type: "BLOB", nullable: true);
            migrationBuilder.AddColumn<long>(name: $"{part}BodySize", table: "History", type: "INTEGER", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<string>(name: $"{part}ContentType", table: "History", type: "TEXT", nullable: true);
        }

        // Keep existing history: copy the old text bodies across and pick the content type out of the stored headers.
        migrationBuilder.Sql("""
            UPDATE History SET
                RequestBodyData = CAST(RequestBody AS BLOB),
                RequestBodySize = COALESCE(length(CAST(RequestBody AS BLOB)), 0),
                RequestContentType = json_extract(RequestHeaders, '$."content-type"'),
                ResponseBodyData = CAST(ResponseBody AS BLOB),
                ResponseBodySize = COALESCE(length(CAST(ResponseBody AS BLOB)), 0),
                ResponseContentType = json_extract(ResponseHeaders, '$."Content-Type"');
            """);

        migrationBuilder.DropColumn(name: "RequestBody", table: "History");
        migrationBuilder.DropColumn(name: "ResponseBody", table: "History");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "RequestBody", table: "History", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ResponseBody", table: "History", type: "TEXT", nullable: true);
        migrationBuilder.Sql("UPDATE History SET RequestBody = CAST(RequestBodyData AS TEXT), ResponseBody = CAST(ResponseBodyData AS TEXT);");

        foreach (var part in new[] { "Request", "Response" })
        {
            migrationBuilder.DropColumn(name: $"{part}BodyData", table: "History");
            migrationBuilder.DropColumn(name: $"{part}BodySize", table: "History");
            migrationBuilder.DropColumn(name: $"{part}ContentType", table: "History");
        }
    }
}
