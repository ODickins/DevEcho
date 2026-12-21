using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DevEcho.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261220122836_FlowExampleRequest : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExampleRequest",
            table: "Flows",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ExampleRequest",
            table: "Flows");
    }
}
