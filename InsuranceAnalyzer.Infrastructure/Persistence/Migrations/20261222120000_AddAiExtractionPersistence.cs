using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InsuranceAnalyzer.Infrastructure.Persistence.Migrations
{
    public partial class AddAiExtractionPersistence : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiExtractionRuns",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PolicyDocumentId = table.Column<int>(type: "int", nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Model = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PromptVersion = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SourceFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    State = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Outcome = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    Eligibility = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    FailureKind = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FinishedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiExtractionRuns", x => x.Id);
                    table.ForeignKey(name: "FK_AiExtractionRuns_PolicyDocuments_PolicyDocumentId", column: x => x.PolicyDocumentId,
                        principalTable: "PolicyDocuments", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiExtractionRuns_Provider", "[Provider] IN ('Mock', 'OpenAI')");
                    table.CheckConstraint("CK_AiExtractionRuns_State", "[State] IN ('Pending', 'Running', 'Finished', 'Cancelled')");
                    table.CheckConstraint("CK_AiExtractionRuns_Outcome", "[Outcome] IS NULL OR [Outcome] IN ('Succeeded', 'RequiresReview', 'NoFindings', 'MockCompleted', 'Disabled', 'NotEligible', 'AuthorizationRequired', 'StalePreparation', 'AlreadyInProgress', 'Failed')");
                    table.CheckConstraint("CK_AiExtractionRuns_Eligibility", "[Eligibility] IS NULL OR [Eligibility] IN ('Ready', 'ReadyWithReview', 'DocumentNotFound', 'ProcessingIncomplete', 'InvalidPageRecords', 'NoUsableText', 'PrivacyPreparationFailed')");
                    table.CheckConstraint("CK_AiExtractionRuns_Failure", "[FailureKind] IS NULL OR [FailureKind] IN ('AuthorizationRequired', 'BudgetExceeded', 'RequestLimit', 'Timeout', 'Authentication', 'RateLimited', 'ServiceUnavailable', 'Network', 'RequestRejected', 'Refused', 'Truncated', 'InvalidResponse', 'ContractViolation', 'StalePreparation', 'ProviderReportedFailure', 'Unexpected')");
                    table.CheckConstraint("CK_AiExtractionRuns_SourceFingerprint", "[SourceFingerprint] IS NULL OR (LEN([SourceFingerprint]) = 64 AND [SourceFingerprint] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%')");
                    table.CheckConstraint("CK_AiExtractionRuns_Timeline", "([StartedUtc] IS NULL OR [StartedUtc] >= [CreatedUtc]) AND ([FinishedUtc] IS NULL OR ([FinishedUtc] >= [CreatedUtc] AND ([StartedUtc] IS NULL OR [FinishedUtc] >= [StartedUtc])))");
                    table.CheckConstraint("CK_AiExtractionRuns_Lifecycle", "([State] = 'Pending' AND [StartedUtc] IS NULL AND [FinishedUtc] IS NULL AND [Outcome] IS NULL) OR ([State] = 'Running' AND [StartedUtc] IS NOT NULL AND [FinishedUtc] IS NULL AND [Outcome] IS NULL) OR ([State] = 'Finished' AND [FinishedUtc] IS NOT NULL AND [Outcome] IS NOT NULL) OR ([State] = 'Cancelled' AND [FinishedUtc] IS NOT NULL AND [Outcome] IS NULL)");
                    table.CheckConstraint("CK_AiExtractionRuns_FailureState", "[FailureKind] IS NULL OR [State] = 'Finished'");
                });

            migrationBuilder.CreateIndex(name: "IX_AiExtractionRuns_PolicyDocumentId_CreatedUtc", table: "AiExtractionRuns",
                columns: new[] { "PolicyDocumentId", "CreatedUtc" });

            migrationBuilder.CreateTable(
                name: "AiExtractionResults",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    ExtractionStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ContractVersion = table.Column<int>(type: "int", nullable: false),
                    ProposalJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    QualityReviewPerformed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiExtractionResults", x => x.RunId);
                    table.ForeignKey(name: "FK_AiExtractionResults_AiExtractionRuns_RunId", column: x => x.RunId,
                        principalTable: "AiExtractionRuns", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiExtractionResults_Status", "[ExtractionStatus] IN ('Completed', 'NeedsReview', 'NoFindings')");
                    table.CheckConstraint("CK_AiExtractionResults_ContractVersion", "[ContractVersion] > 0");
                    table.CheckConstraint("CK_AiExtractionResults_ProposalJson", "ISJSON([ProposalJson], OBJECT) = 1");
                });

            migrationBuilder.CreateTable(
                name: "AiSourceEvidence",
                columns: table => new
                {
                    ResultId = table.Column<long>(type: "bigint", nullable: false),
                    FieldPath = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    SourceOrdinal = table.Column<int>(type: "int", nullable: false),
                    PageNumber = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiSourceEvidence", x => new { x.ResultId, x.FieldPath, x.SourceOrdinal });
                    table.ForeignKey(name: "FK_AiSourceEvidence_AiExtractionResults_ResultId", column: x => x.ResultId,
                        principalTable: "AiExtractionResults", principalColumn: "RunId", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiSourceEvidence_Location", "LEN([FieldPath]) > 0 AND [SourceOrdinal] >= 0 AND [PageNumber] > 0");
                });

            migrationBuilder.CreateIndex(name: "IX_AiSourceEvidence_ResultId_PageNumber", table: "AiSourceEvidence",
                columns: new[] { "ResultId", "PageNumber" });

            migrationBuilder.CreateTable(
                name: "AiQualityReviewFlags",
                columns: table => new
                {
                    ResultId = table.Column<long>(type: "bigint", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    FieldPath = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    PageNumbersJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiQualityReviewFlags", x => new { x.ResultId, x.Ordinal });
                    table.ForeignKey(name: "FK_AiQualityReviewFlags_AiExtractionResults_ResultId", column: x => x.ResultId,
                        principalTable: "AiExtractionResults", principalColumn: "RunId", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiQualityReviewFlags_Code", "[Code] IN ('LiteralValueNotSupported', 'PercentageNotSupported', 'DateNotClearlySupported', 'ClassificationNotSupported', 'RuleTextNotDirectlySupported', 'EmptyFinding')");
                    table.CheckConstraint("CK_AiQualityReviewFlags_Location", "[Ordinal] >= 0 AND LEN([FieldPath]) > 0");
                    table.CheckConstraint("CK_AiQualityReviewFlags_Pages", "ISJSON([PageNumbersJson], ARRAY) = 1");
                });

            migrationBuilder.CreateTable(
                name: "AiExtractionAuthorizations",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    ApprovedFingerprintHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    AuthorizedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ConsentVersion = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AuthorizedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiExtractionAuthorizations", x => x.RunId);
                    table.ForeignKey(name: "FK_AiExtractionAuthorizations_AiExtractionRuns_RunId", column: x => x.RunId,
                        principalTable: "AiExtractionRuns", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiExtractionAuthorizations_Fingerprint", "LEN([ApprovedFingerprintHash]) = 64 AND [ApprovedFingerprintHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'");
                    table.CheckConstraint("CK_AiExtractionAuthorizations_Metadata", "LEN([AuthorizedBy]) > 0 AND LEN([ConsentVersion]) > 0 AND ([ExpiresUtc] IS NULL OR [ExpiresUtc] > [AuthorizedUtc])");
                });

            migrationBuilder.CreateTable(
                name: "AiUsageDiagnostics",
                columns: table => new
                {
                    RunId = table.Column<long>(type: "bigint", nullable: false),
                    InputTokens = table.Column<int>(type: "int", nullable: true),
                    OutputTokens = table.Column<int>(type: "int", nullable: true),
                    CachedInputTokens = table.Column<int>(type: "int", nullable: true),
                    TotalTokens = table.Column<int>(type: "int", nullable: true),
                    EstimatedMaximumUsd = table.Column<decimal>(type: "decimal(28,12)", precision: 28, scale: 12, nullable: false),
                    ReportedCostUsd = table.Column<decimal>(type: "decimal(28,12)", precision: 28, scale: 12, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiUsageDiagnostics", x => x.RunId);
                    table.ForeignKey(name: "FK_AiUsageDiagnostics_AiExtractionRuns_RunId", column: x => x.RunId,
                        principalTable: "AiExtractionRuns", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("CK_AiUsageDiagnostics_Tokens", "([InputTokens] IS NULL AND [OutputTokens] IS NULL AND [CachedInputTokens] IS NULL AND [TotalTokens] IS NULL) OR ([InputTokens] IS NOT NULL AND [OutputTokens] IS NOT NULL AND [TotalTokens] IS NOT NULL AND [InputTokens] >= 0 AND [OutputTokens] >= 0 AND CONVERT(bigint, [InputTokens]) + [OutputTokens] = [TotalTokens] AND ([CachedInputTokens] IS NULL OR ([CachedInputTokens] >= 0 AND [CachedInputTokens] <= [InputTokens])))");
                    table.CheckConstraint("CK_AiUsageDiagnostics_Cost", "[EstimatedMaximumUsd] >= 0 AND ([ReportedCostUsd] IS NULL OR ([ReportedCostUsd] >= 0 AND [TotalTokens] IS NOT NULL))");
                });

        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "AiUsageDiagnostics");
            migrationBuilder.DropTable(name: "AiExtractionAuthorizations");
            migrationBuilder.DropTable(name: "AiQualityReviewFlags");
            migrationBuilder.DropTable(name: "AiSourceEvidence");
            migrationBuilder.DropTable(name: "AiExtractionResults");
            migrationBuilder.DropTable(name: "AiExtractionRuns");
        }
    }
}
