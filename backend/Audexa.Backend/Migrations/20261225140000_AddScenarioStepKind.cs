using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Audexa.Backend.Data;

#nullable disable

namespace Audexa.Backend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261225140000_AddScenarioStepKind")]
public partial class AddScenarioStepKind : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Kind",
            table: "ScenarioSteps",
            type: "TEXT",
            maxLength: 16,
            nullable: false,
            defaultValue: "audio");

        migrationBuilder.Sql("""
            UPDATE ScenarioSteps
            SET Kind = CASE
                WHEN ApiOperationId IS NOT NULL THEN 'api'
                WHEN VideoFileId IS NOT NULL THEN 'video'
                ELSE 'audio'
            END;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Kind", table: "ScenarioSteps");
    }
}
