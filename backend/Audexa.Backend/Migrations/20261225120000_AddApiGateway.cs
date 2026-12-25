using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Audexa.Backend.Data;

#nullable disable

namespace Audexa.Backend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261225120000_AddApiGateway")]
public partial class AddApiGateway : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ApiIntegrations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                BaseUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                TimeoutMs = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ApiIntegrations", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ApiOperations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                IntegrationId = table.Column<Guid>(type: "TEXT", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Method = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                PathTemplate = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                HeadersJson = table.Column<string>(type: "TEXT", nullable: false),
                BodyTemplateJson = table.Column<string>(type: "TEXT", nullable: true),
                TimeoutMs = table.Column<int>(type: "INTEGER", nullable: true),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApiOperations", x => x.Id);
                table.ForeignKey("FK_ApiOperations_ApiIntegrations_IntegrationId", x => x.IntegrationId,
                    "ApiIntegrations", "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_ApiOperations_IntegrationId", "ApiOperations", "IntegrationId");

        migrationBuilder.AddColumn<Guid>(
            name: "ApiOperationId", table: "ScenarioSteps", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "ApiParametersJson", table: "ScenarioSteps", type: "TEXT", nullable: true);

        migrationBuilder.CreateIndex("IX_ScenarioSteps_ApiOperationId", "ScenarioSteps", "ApiOperationId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_ScenarioSteps_ApiOperationId", "ScenarioSteps");
        migrationBuilder.DropColumn("ApiOperationId", "ScenarioSteps");
        migrationBuilder.DropColumn("ApiParametersJson", "ScenarioSteps");
        migrationBuilder.DropTable("ApiOperations");
        migrationBuilder.DropTable("ApiIntegrations");
    }
}
