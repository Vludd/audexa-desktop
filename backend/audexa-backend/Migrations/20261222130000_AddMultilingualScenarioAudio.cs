using audexa_backend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace audexa_backend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261222130000_AddMultilingualScenarioAudio")]
public partial class AddMultilingualScenarioAudio : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PrimaryLanguage",
            table: "ScenarioSteps",
            type: "TEXT",
            maxLength: 8,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ScenarioStepAudioTracks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                ScenarioStepId = table.Column<Guid>(type: "TEXT", nullable: false),
                LanguageCode = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                AudioFileId = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScenarioStepAudioTracks", x => x.Id);
                table.ForeignKey(
                    name: "FK_ScenarioStepAudioTracks_AudioFiles_AudioFileId",
                    column: x => x.AudioFileId,
                    principalTable: "AudioFiles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ScenarioStepAudioTracks_ScenarioSteps_ScenarioStepId",
                    column: x => x.ScenarioStepId,
                    principalTable: "ScenarioSteps",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "TranslationRoutes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                AudioConfigurationId = table.Column<Guid>(type: "TEXT", nullable: false),
                LanguageCode = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                TransmitterName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                RfChannel = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                OutputId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TranslationRoutes", x => x.Id);
                table.ForeignKey(
                    name: "FK_TranslationRoutes_AudioConfigurations_AudioConfigurationId",
                    column: x => x.AudioConfigurationId,
                    principalTable: "AudioConfigurations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ScenarioStepAudioTracks_AudioFileId",
            table: "ScenarioStepAudioTracks",
            column: "AudioFileId");
        migrationBuilder.CreateIndex(
            name: "IX_ScenarioStepAudioTracks_ScenarioStepId_LanguageCode",
            table: "ScenarioStepAudioTracks",
            columns: new[] { "ScenarioStepId", "LanguageCode" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_TranslationRoutes_AudioConfigurationId_LanguageCode",
            table: "TranslationRoutes",
            columns: new[] { "AudioConfigurationId", "LanguageCode" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_TranslationRoutes_AudioConfigurationId_OutputId",
            table: "TranslationRoutes",
            columns: new[] { "AudioConfigurationId", "OutputId" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ScenarioStepAudioTracks");
        migrationBuilder.DropTable(name: "TranslationRoutes");
        migrationBuilder.DropColumn(name: "PrimaryLanguage", table: "ScenarioSteps");
    }
}
