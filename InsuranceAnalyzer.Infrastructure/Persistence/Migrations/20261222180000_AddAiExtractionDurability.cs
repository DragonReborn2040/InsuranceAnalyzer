using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InsuranceAnalyzer.Infrastructure.Persistence.Migrations
{
    public partial class AddAiExtractionDurability : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiAuthorizationConsumptions",
                columns: table => new
                {
                    ApprovalHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    ConsumedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReextractionAuthorized = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiAuthorizationConsumptions", x => x.ApprovalHash);
                    table.CheckConstraint("CK_AiAuthorizationConsumptions_Hash",
                        "LEN([ApprovalHash]) = 64 AND [ApprovalHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'");
                    table.CheckConstraint("CK_AiAuthorizationConsumptions_RunId", "[RunId] > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiAuthorizationConsumptions_RunId",
                table: "AiAuthorizationConsumptions", column: "RunId", unique: true);

            // Existing multiple Running rows would prevent creation. Do not
            // silently recover or remove historical rows during migration.
            migrationBuilder.CreateIndex(
                name: "IX_AiExtractionRuns_PolicyDocumentId",
                table: "AiExtractionRuns", column: "PolicyDocumentId",
                unique: true, filter: "[State] = 'Running'");

            migrationBuilder.CreateIndex(
                name: "IX_AiExtractionRuns_PolicyDocumentId_Provider_Model_PromptVersion_SourceFingerprint",
                table: "AiExtractionRuns",
                columns: new[] { "PolicyDocumentId", "Provider", "Model", "PromptVersion", "SourceFingerprint" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AiExtractionRuns_PolicyDocumentId",
                table: "AiExtractionRuns");
            migrationBuilder.DropIndex(
                name: "IX_AiExtractionRuns_PolicyDocumentId_Provider_Model_PromptVersion_SourceFingerprint",
                table: "AiExtractionRuns");
            migrationBuilder.DropTable(name: "AiAuthorizationConsumptions");
        }
    }
}
