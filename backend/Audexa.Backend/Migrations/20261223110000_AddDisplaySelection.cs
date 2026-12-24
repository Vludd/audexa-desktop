using Audexa.Backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Audexa.Backend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261223110000_AddDisplaySelection")]
public partial class AddDisplaySelection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsSelected",
            table: "DisplayDevices",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsSelected",
            table: "DisplayDevices");
    }
}
