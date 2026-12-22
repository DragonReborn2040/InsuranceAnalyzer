using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Core.Entities.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InsuranceAnalyzer.Tests.Persistence;

public sealed class AiPersistenceModelTests
{
    private const string Previous = "20261124140512_AddPolicyDocumentPages";
    private const string Current = "20261222120000_AddAiExtractionPersistence";

    // Neither building the model nor generating migration SQL opens a connection.
    private static InsuranceAnalyzerDbContext CreateContext() => new(
        new DbContextOptionsBuilder<InsuranceAnalyzerDbContext>()
            .UseSqlServer("Server=localhost;Database=InsuranceAnalyzer_SchemaOnly;Integrated Security=true;TrustServerCertificate=true")
            .Options);

    private static readonly string[] Tables =
    [
        "AiExtractionRuns", "AiExtractionResults", "AiSourceEvidence",
        "AiQualityReviewFlags", "AiExtractionAuthorizations", "AiUsageDiagnostics"
    ];

    private static IEntityType Entity<T>(InsuranceAnalyzerDbContext db)
        => db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(T))!;

    [Theory]
    [InlineData(typeof(AiExtractionRun), "AiExtractionRuns", typeof(PolicyDocument), false)]
    [InlineData(typeof(AiExtractionResult), "AiExtractionResults", typeof(AiExtractionRun), true)]
    [InlineData(typeof(AiSourceEvidence), "AiSourceEvidence", typeof(AiExtractionResult), false)]
    [InlineData(typeof(AiQualityReviewFlag), "AiQualityReviewFlags", typeof(AiExtractionResult), false)]
    [InlineData(typeof(AiExtractionAuthorization), "AiExtractionAuthorizations", typeof(AiExtractionRun), true)]
    [InlineData(typeof(AiUsageDiagnostic), "AiUsageDiagnostics", typeof(AiExtractionRun), true)]
    public void EntitiesHaveExactlyOneRequiredParentAndOneCascadePath(
        Type type, string table, Type parent, bool unique)
    {
        using var db = CreateContext();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(type)!;
        Assert.Equal(table, entity.GetTableName());
        var fk = Assert.Single(entity.GetForeignKeys());
        Assert.Equal(parent, fk.PrincipalEntityType.ClrType);
        Assert.Equal(unique, fk.IsUnique);
        Assert.True(fk.IsRequired);
        Assert.Equal(DeleteBehavior.Cascade, fk.DeleteBehavior);
        if (unique)
            Assert.Equal(entity.FindPrimaryKey()!.Properties.Select(p => p.Name),
                fk.Properties.Select(p => p.Name));
    }

    [Fact]
    public void ExistingPageAndPolicyRelationshipsAreUnchanged()
    {
        using var db = CreateContext();
        var page = Entity<PolicyDocumentPage>(db);
        Assert.Contains(page.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(x => x.Name).SequenceEqual(["PolicyDocumentId", "PageNumber"]));
        Assert.Equal(DeleteBehavior.Cascade, Assert.Single(page.GetForeignKeys()).DeleteBehavior);
        var document = Entity<PolicyDocument>(db);
        Assert.Equal(typeof(InsurancePolicy), Assert.Single(document.GetForeignKeys()).PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, Assert.Single(document.GetForeignKeys()).DeleteBehavior);
        Assert.DoesNotContain(Entity<PolicyCalculation>(db).GetForeignKeys(),
            fk => fk.PrincipalEntityType.ClrType.Namespace == typeof(AiExtractionRun).Namespace);
    }

    [Fact]
    public void RunHasNonUniqueHistoryIndexAndRowVersion()
    {
        using var db = CreateContext();
        var entity = Entity<AiExtractionRun>(db);
        Assert.Contains(entity.GetIndexes(), index => !index.IsUnique &&
            index.Properties.Select(x => x.Name).SequenceEqual(["PolicyDocumentId", "CreatedUtc"]));
        var version = entity.FindProperty(nameof(AiExtractionRun.RowVersion))!;
        Assert.True(version.IsConcurrencyToken);
        Assert.False(version.IsNullable);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
        Assert.Equal("rowversion", version.GetColumnType());
        Assert.Equal("Pending", new AiExtractionRun().State);
    }

    [Fact]
    public void ProposalAndEvidenceHaveBoundedKeysAndNoHumanVerificationColumns()
    {
        using var db = CreateContext();
        var result = Entity<AiExtractionResult>(db);
        Assert.Equal("nvarchar(max)", result.FindProperty(nameof(AiExtractionResult.ProposalJson))!.GetColumnType());
        Assert.False(result.FindProperty(nameof(AiExtractionResult.ProposalJson))!.IsNullable);
        Assert.DoesNotContain(result.GetProperties(), p => p.Name.Contains("Verified", StringComparison.OrdinalIgnoreCase));
        var evidence = Entity<AiSourceEvidence>(db);
        Assert.Equal(new[] { "ResultId", "FieldPath", "SourceOrdinal" },
            evidence.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.Equal(256, evidence.FindProperty(nameof(AiSourceEvidence.FieldPath))!.GetMaxLength());
        Assert.Contains(evidence.GetIndexes(), index =>
            index.Properties.Select(x => x.Name).SequenceEqual(["ResultId", "PageNumber"]));
        Assert.DoesNotContain(evidence.GetProperties(), p => p.Name == "PolicyDocumentPageId");
    }

    [Fact]
    public void AuthorizationStoresDigestNotPreviewAndUsagePreservesUnknownValues()
    {
        using var db = CreateContext();
        var authorization = Entity<AiExtractionAuthorization>(db);
        Assert.Equal(64, authorization.FindProperty(nameof(AiExtractionAuthorization.ApprovedFingerprintHash))!.GetMaxLength());
        Assert.DoesNotContain(authorization.GetProperties(), p =>
            p.Name is "ApiKey" or "Fingerprint" or "PageData" or "Preview" or "Instructions");
        var usage = Entity<AiUsageDiagnostic>(db);
        foreach (var name in new[] { "InputTokens", "OutputTokens", "CachedInputTokens", "TotalTokens", "ReportedCostUsd" })
            Assert.True(usage.FindProperty(name)!.IsNullable);
        foreach (var name in new[] { "EstimatedMaximumUsd", "ReportedCostUsd" })
        {
            var property = usage.FindProperty(name)!;
            Assert.Equal(28, property.GetPrecision());
            Assert.Equal(12, property.GetScale());
        }
        Assert.Null(new AiUsageDiagnostic().ReportedCostUsd);
    }

    [Fact]
    public void PersistedEnumNamesCoverCurrentApplicationContracts()
    {
        using var db = CreateContext();
        var runChecks = Entity<AiExtractionRun>(db).GetCheckConstraints().ToDictionary(c => c.Name!);
        foreach (var value in Enum.GetNames<InsuranceAnalyzer.Application.Ai.AiInputEligibility>())
            Assert.Contains($"'{value}'", runChecks["CK_AiExtractionRuns_Eligibility"].Sql);
        foreach (var value in Enum.GetNames<InsuranceAnalyzer.Application.Ai.AiFailureKind>())
            Assert.Contains($"'{value}'", runChecks["CK_AiExtractionRuns_Failure"].Sql);
        foreach (var value in Enum.GetNames<InsuranceAnalyzer.Application.Ai.AiOrchestrationOutcome>()
            .Where(value => value != "Ready"))
            Assert.Contains($"'{value}'", runChecks["CK_AiExtractionRuns_Outcome"].Sql);
        var flagCheck = Entity<AiQualityReviewFlag>(db).GetCheckConstraints()
            .Single(c => c.Name == "CK_AiQualityReviewFlags_Code");
        foreach (var value in Enum.GetNames<InsuranceAnalyzer.Application.Ai.AiQualityReviewCode>())
            Assert.Contains($"'{value}'", flagCheck.Sql);
    }

    [Fact]
    public void SnapshotMatchesRuntimeModel()
    {
        using var db = CreateContext();
        Assert.Equal("20261222180000_AddAiExtractionDurability", db.Database.GetMigrations().Last());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void MigrationIsAdditiveAndRollbackOnlyDropsAiTables()
    {
        using var db = CreateContext();
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(Previous, Current);
        var down = migrator.GenerateScript(Current, Previous);
        foreach (var table in Tables)
        {
            Assert.Contains($"CREATE TABLE [{table}]", up);
            Assert.Contains($"DROP TABLE [{table}]", down);
        }
        Assert.DoesNotContain("DROP TABLE", up);
        Assert.DoesNotContain("ALTER TABLE [PolicyDocuments]", up);
        Assert.DoesNotContain("ALTER TABLE [PolicyDocumentPages]", up);
        Assert.DoesNotContain("DROP TABLE [PolicyDocuments]", down);
        Assert.DoesNotContain("DROP TABLE [PolicyDocumentPages]", down);
        Assert.Contains("ISJSON([ProposalJson], OBJECT) = 1", up);
        Assert.Contains("ISJSON([PageNumbersJson], ARRAY) = 1", up);
        Assert.Contains("CONVERT(bigint, [InputTokens]) + [OutputTokens] = [TotalTokens]", up);
        Assert.Contains("ON DELETE CASCADE", up);
        Assert.True(down.IndexOf("DROP TABLE [AiSourceEvidence]", StringComparison.Ordinal) <
            down.IndexOf("DROP TABLE [AiExtractionResults]", StringComparison.Ordinal));
        Assert.True(down.IndexOf("DROP TABLE [AiExtractionResults]", StringComparison.Ordinal) <
            down.IndexOf("DROP TABLE [AiExtractionRuns]", StringComparison.Ordinal));
    }

    [Fact]
    public void IdempotentMigrationScriptIncludesHistoryGuard()
    {
        using var db = CreateContext();
        var script = db.GetService<IMigrator>().GenerateScript(Previous, Current,
            MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("__EFMigrationsHistory", script);
        Assert.Contains(Current, script);
        Assert.Contains("CREATE TABLE [AiExtractionRuns]", script);
    }
}
