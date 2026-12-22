using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Core.Entities.Ai;
using Microsoft.EntityFrameworkCore;

namespace InsuranceAnalyzer.Infrastructure.Persistence;

internal static class AiPersistenceConfiguration
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AiExtractionRun>(e =>
        {
            e.ToTable("AiExtractionRuns", t =>
            {
                t.HasCheckConstraint("CK_AiExtractionRuns_Provider", "[Provider] IN ('Mock', 'OpenAI')");
                t.HasCheckConstraint("CK_AiExtractionRuns_State", "[State] IN ('Pending', 'Running', 'Finished', 'Cancelled')");
                t.HasCheckConstraint("CK_AiExtractionRuns_Outcome", "[Outcome] IS NULL OR [Outcome] IN ('Succeeded', 'RequiresReview', 'NoFindings', 'MockCompleted', 'Disabled', 'NotEligible', 'AuthorizationRequired', 'StalePreparation', 'AlreadyInProgress', 'Failed')");
                t.HasCheckConstraint("CK_AiExtractionRuns_Eligibility", "[Eligibility] IS NULL OR [Eligibility] IN ('Ready', 'ReadyWithReview', 'DocumentNotFound', 'ProcessingIncomplete', 'InvalidPageRecords', 'NoUsableText', 'PrivacyPreparationFailed')");
                t.HasCheckConstraint("CK_AiExtractionRuns_Failure", "[FailureKind] IS NULL OR [FailureKind] IN ('AuthorizationRequired', 'BudgetExceeded', 'RequestLimit', 'Timeout', 'Authentication', 'RateLimited', 'ServiceUnavailable', 'Network', 'RequestRejected', 'Refused', 'Truncated', 'InvalidResponse', 'ContractViolation', 'StalePreparation', 'ProviderReportedFailure', 'Unexpected')");
                t.HasCheckConstraint("CK_AiExtractionRuns_SourceFingerprint", "[SourceFingerprint] IS NULL OR (LEN([SourceFingerprint]) = 64 AND [SourceFingerprint] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%')");
                t.HasCheckConstraint("CK_AiExtractionRuns_Timeline", "([StartedUtc] IS NULL OR [StartedUtc] >= [CreatedUtc]) AND ([FinishedUtc] IS NULL OR ([FinishedUtc] >= [CreatedUtc] AND ([StartedUtc] IS NULL OR [FinishedUtc] >= [StartedUtc])))");
                t.HasCheckConstraint("CK_AiExtractionRuns_Lifecycle", "([State] = 'Pending' AND [StartedUtc] IS NULL AND [FinishedUtc] IS NULL AND [Outcome] IS NULL) OR ([State] = 'Running' AND [StartedUtc] IS NOT NULL AND [FinishedUtc] IS NULL AND [Outcome] IS NULL) OR ([State] = 'Finished' AND [FinishedUtc] IS NOT NULL AND [Outcome] IS NOT NULL) OR ([State] = 'Cancelled' AND [FinishedUtc] IS NOT NULL AND [Outcome] IS NULL)");
                t.HasCheckConstraint("CK_AiExtractionRuns_FailureState", "[FailureKind] IS NULL OR [State] = 'Finished'");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityColumn();
            e.Property(x => x.Provider).HasMaxLength(30).IsRequired();
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.PromptVersion).HasMaxLength(100);
            e.Property(x => x.SourceFingerprint).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(30).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(40);
            e.Property(x => x.Eligibility).HasMaxLength(40);
            e.Property(x => x.FailureKind).HasMaxLength(40);
            e.Property(x => x.RowVersion).IsRequired().IsRowVersion();
            e.HasOne<PolicyDocument>().WithMany()
                .HasForeignKey(x => x.PolicyDocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PolicyDocumentId, x.CreatedUtc });
            e.HasIndex(x => x.PolicyDocumentId).IsUnique().HasFilter("[State] = 'Running'");
            e.HasIndex(x => new { x.PolicyDocumentId, x.Provider, x.Model, x.PromptVersion, x.SourceFingerprint });
        });

        modelBuilder.Entity<AiAuthorizationConsumption>(e =>
        {
            e.ToTable("AiAuthorizationConsumptions", t =>
            {
                t.HasCheckConstraint("CK_AiAuthorizationConsumptions_Hash",
                    "LEN([ApprovalHash]) = 64 AND [ApprovalHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'");
                t.HasCheckConstraint("CK_AiAuthorizationConsumptions_RunId", "[RunId] > 0");
            });
            e.HasKey(x => x.ApprovalHash);
            e.Property(x => x.ApprovalHash).HasMaxLength(64).IsRequired().ValueGeneratedNever();
            e.HasIndex(x => x.RunId).IsUnique();
        });

        modelBuilder.Entity<AiExtractionResult>(e =>
        {
            e.ToTable("AiExtractionResults", t =>
            {
                t.HasCheckConstraint("CK_AiExtractionResults_Status", "[ExtractionStatus] IN ('Completed', 'NeedsReview', 'NoFindings')");
                t.HasCheckConstraint("CK_AiExtractionResults_ContractVersion", "[ContractVersion] > 0");
                t.HasCheckConstraint("CK_AiExtractionResults_ProposalJson", "ISJSON([ProposalJson], OBJECT) = 1");
            });
            e.HasKey(x => x.RunId);
            e.Property(x => x.RunId).ValueGeneratedNever();
            e.Property(x => x.ExtractionStatus).HasMaxLength(30).IsRequired();
            e.Property(x => x.ProposalJson).IsRequired();
            e.HasOne<AiExtractionRun>().WithOne()
                .HasForeignKey<AiExtractionResult>(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiSourceEvidence>(e =>
        {
            e.ToTable("AiSourceEvidence", t =>
            {
                t.HasCheckConstraint("CK_AiSourceEvidence_Location", "LEN([FieldPath]) > 0 AND [SourceOrdinal] >= 0 AND [PageNumber] > 0");
            });
            e.HasKey(x => new { x.ResultId, x.FieldPath, x.SourceOrdinal });
            e.Property(x => x.ResultId).ValueGeneratedNever();
            e.Property(x => x.FieldPath).HasMaxLength(256).IsRequired().ValueGeneratedNever();
            e.Property(x => x.SourceOrdinal).ValueGeneratedNever();
            e.HasOne<AiExtractionResult>().WithMany()
                .HasForeignKey(x => x.ResultId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ResultId, x.PageNumber });
        });

        modelBuilder.Entity<AiQualityReviewFlag>(e =>
        {
            e.ToTable("AiQualityReviewFlags", t =>
            {
                t.HasCheckConstraint("CK_AiQualityReviewFlags_Code", "[Code] IN ('LiteralValueNotSupported', 'PercentageNotSupported', 'DateNotClearlySupported', 'ClassificationNotSupported', 'RuleTextNotDirectlySupported', 'EmptyFinding')");
                t.HasCheckConstraint("CK_AiQualityReviewFlags_Location", "[Ordinal] >= 0 AND LEN([FieldPath]) > 0");
                t.HasCheckConstraint("CK_AiQualityReviewFlags_Pages", "ISJSON([PageNumbersJson], ARRAY) = 1");
            });
            e.HasKey(x => new { x.ResultId, x.Ordinal });
            e.Property(x => x.ResultId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.Code).HasMaxLength(64).IsRequired();
            e.Property(x => x.FieldPath).HasMaxLength(256).IsRequired();
            e.Property(x => x.PageNumbersJson).IsRequired();
            e.HasOne<AiExtractionResult>().WithMany()
                .HasForeignKey(x => x.ResultId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiExtractionAuthorization>(e =>
        {
            e.ToTable("AiExtractionAuthorizations", t =>
            {
                t.HasCheckConstraint("CK_AiExtractionAuthorizations_Fingerprint", "LEN([ApprovedFingerprintHash]) = 64 AND [ApprovedFingerprintHash] COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'");
                t.HasCheckConstraint("CK_AiExtractionAuthorizations_Metadata", "LEN([AuthorizedBy]) > 0 AND LEN([ConsentVersion]) > 0 AND ([ExpiresUtc] IS NULL OR [ExpiresUtc] > [AuthorizedUtc])");
            });
            e.HasKey(x => x.RunId);
            e.Property(x => x.RunId).ValueGeneratedNever();
            e.Property(x => x.ApprovedFingerprintHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.AuthorizedBy).HasMaxLength(200).IsRequired();
            e.Property(x => x.ConsentVersion).HasMaxLength(100).IsRequired();
            e.HasOne<AiExtractionRun>().WithOne()
                .HasForeignKey<AiExtractionAuthorization>(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiUsageDiagnostic>(e =>
        {
            e.ToTable("AiUsageDiagnostics", t =>
            {
                t.HasCheckConstraint("CK_AiUsageDiagnostics_Tokens", "([InputTokens] IS NULL AND [OutputTokens] IS NULL AND [CachedInputTokens] IS NULL AND [TotalTokens] IS NULL) OR ([InputTokens] IS NOT NULL AND [OutputTokens] IS NOT NULL AND [TotalTokens] IS NOT NULL AND [InputTokens] >= 0 AND [OutputTokens] >= 0 AND CONVERT(bigint, [InputTokens]) + [OutputTokens] = [TotalTokens] AND ([CachedInputTokens] IS NULL OR ([CachedInputTokens] >= 0 AND [CachedInputTokens] <= [InputTokens])))");
                t.HasCheckConstraint("CK_AiUsageDiagnostics_Cost", "[EstimatedMaximumUsd] >= 0 AND ([ReportedCostUsd] IS NULL OR ([ReportedCostUsd] >= 0 AND [TotalTokens] IS NOT NULL))");
            });
            e.HasKey(x => x.RunId);
            e.Property(x => x.RunId).ValueGeneratedNever();
            e.Property(x => x.EstimatedMaximumUsd).HasPrecision(28, 12);
            e.Property(x => x.ReportedCostUsd).HasPrecision(28, 12);
            e.HasOne<AiExtractionRun>().WithOne()
                .HasForeignKey<AiUsageDiagnostic>(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });

    }
}
