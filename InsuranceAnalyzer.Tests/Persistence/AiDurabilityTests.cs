using System.Text.Json;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Core.Entities.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InsuranceAnalyzer.Tests.Persistence;

public sealed class AiDurabilityTests
{
    private const string Previous = "20261222120000_AddAiExtractionPersistence";
    private const string Current = "20261222180000_AddAiExtractionDurability";

    private static InsuranceAnalyzerDbContext Context() => new(
        new DbContextOptionsBuilder<InsuranceAnalyzerDbContext>()
            .UseSqlServer("Server=localhost;Database=SchemaOnly;Integrated Security=true;TrustServerCertificate=true")
            .Options);

    [Theory]
    [InlineData(true, false, false, false, AiPersistedRefusalReason.DocumentBusy)]
    [InlineData(true, true, true, true, AiPersistedRefusalReason.DocumentBusy)]
    [InlineData(false, true, false, true, AiPersistedRefusalReason.ApprovalAlreadyConsumed)]
    [InlineData(false, true, true, false, AiPersistedRefusalReason.ApprovalAlreadyConsumed)]
    [InlineData(false, false, true, false, AiPersistedRefusalReason.DuplicateAttempt)]
    [InlineData(false, false, true, true, null)]
    [InlineData(false, false, false, false, null)]
    public void AdmissionNeverOverridesActiveRunOrConsumedApproval(bool active, bool consumed,
        bool duplicate, bool explicitReextraction, AiPersistedRefusalReason? expected)
        => Assert.Equal(expected, AiDurability.Admission(active, consumed, duplicate, explicitReextraction));

    [Fact]
    public void ApprovalConsumptionIsStableAndIndependentOfFingerprintAndDocument()
    {
        var id = Guid.Parse("11ffac10-0bc7-4045-8135-b6b806e83c20");
        var now = new DateTime(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
        var a = new AiPersistedAuthorization
        {
            ApprovalId = id, AllowReextraction = true, Fingerprint = "not stored",
            AuthorizedBy = "opaque", ConsentVersion = "v1",
            AuthorizedUtc = now, ExpiresUtc = now.AddMinutes(5)
        };
        var row = AiDurability.Consume(42, a, now);
        Assert.Equal(AiDurability.ApprovalHash(id), row.ApprovalHash);
        Assert.Equal(64, row.ApprovalHash.Length);
        Assert.NotEqual(id.ToString("N"), row.ApprovalHash);
        Assert.NotEqual(AiDurability.ApprovalHash(Guid.NewGuid()), row.ApprovalHash);
        Assert.Equal(42L, row.RunId);
        Assert.Equal(now, row.ConsumedUtc);
        Assert.True(row.ReextractionAuthorized);
    }

    [Fact]
    public void EmptyApprovalIdentityCannotBeHashed()
        => Assert.Throws<ArgumentException>(() => AiDurability.ApprovalHash(Guid.Empty));

    [Fact]
    public void DocumentAndApprovalLocksAreStableAndDistinct()
    {
        Assert.Equal("InsuranceAnalyzer:AI:document:7", AiDatabaseLock.DocumentResource(7));
        Assert.NotEqual(AiDatabaseLock.DocumentResource(7), AiDatabaseLock.DocumentResource(8));
        var digest = AiDurability.ApprovalHash(Guid.NewGuid());
        Assert.NotEqual(AiDatabaseLock.DocumentResource(7), AiDatabaseLock.ApprovalResource(digest));
        Assert.Equal("InsuranceAnalyzer:AI:approval:" + digest, AiDatabaseLock.ApprovalResource(digest));
    }

    private static readonly DateTime Now = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Version = [1, 2, 3, 4, 5, 6, 7, 8];

    private static AiInterruptedRunRecoveryRequest Request(bool confirmed = true, byte[]? rowVersion = null,
        int documentId = 7, long runId = 42) => new()
    {
        DocumentId = documentId, RunId = runId, ConfirmedNoActiveWorker = confirmed,
        ExpectedRowVersion = rowVersion ?? Version.ToArray()
    };

    private static AiExtractionRun Run(int ageMinutes = 121, string state = "Running") => new()
    {
        Id = 42, PolicyDocumentId = 7, State = state, StartedUtc = Now.AddMinutes(-ageMinutes),
        CreatedUtc = Now.AddMinutes(-ageMinutes), RowVersion = Version.ToArray()
    };

    [Fact]
    public void RecoveryRequiresAnOldRunningRowAndExplicitConfirmation()
    {
        Assert.True(AiDurability.CanRecover(Run(), Request(), Now));
        Assert.False(AiDurability.CanRecover(Run(), Request(confirmed: false), Now));
        Assert.False(AiDurability.CanRecover(null, Request(), Now));
        Assert.False(AiDurability.CanRecover(Run(state: "Finished"), Request(), Now));
        Assert.False(AiDurability.CanRecover(Run(state: "Cancelled"), Request(), Now));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(119, false)]
    [InlineData(120, true)]
    [InlineData(121, true)]
    public void RecoveryMinimumAgeIsConservativeNotAutomatic(int minutes, bool expected)
        => Assert.Equal(expected, AiDurability.CanRecover(Run(minutes), Request(), Now));

    [Fact]
    public void RecoveryRejectsWrongVersionOrIdentity()
    {
        Assert.False(AiDurability.CanRecover(Run(), Request(rowVersion: new byte[8]), Now));
        Assert.False(AiDurability.CanRecover(Run(), Request(rowVersion: [1]), Now));
        Assert.False(AiDurability.CanRecover(Run(), Request(documentId: 8), Now));
        Assert.False(AiDurability.CanRecover(Run(), Request(runId: 999), Now));
    }

    [Fact]
    public async Task RecoveryRefusesUnconfirmedOrLocallyBusyWithoutConnecting()
    {
        var gate = new AiExecutionGate();
        var recovery = new AiInterruptedRunRecoveryService(null!, gate);
        Assert.Equal(AiRecoveryOutcome.InvalidRequest, await recovery.RecoverAsync(Request(false)));
        Assert.True(gate.TryEnter(7));
        try { Assert.Equal(AiRecoveryOutcome.Busy, await recovery.RecoverAsync(Request())); }
        finally { gate.Exit(7); }
    }

    [Fact]
    public void AuditOnlyContainsFixedEventAndAllowlistedIdentifiers()
    {
        var audit = AiAudit.Create(AiAuditAction.RunFinished, 7, 42,
            AiOrchestrationOutcome.Failed, AiFailureKind.Timeout);
        Assert.Equal("AiExtractionRun", audit.EntityName);
        Assert.Equal("42", audit.EntityId);
        Assert.Equal("RunFinished", audit.Action);
        using var json = JsonDocument.Parse(audit.DetailsJson!);
        Assert.Equal(new[] { "DocumentId", "RunId", "Outcome", "FailureKind" },
            json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(7, json.RootElement.GetProperty("DocumentId").GetInt32());
        Assert.Equal("Timeout", json.RootElement.GetProperty("FailureKind").GetString());
        var refused = AiAudit.Create(AiAuditAction.AdmissionReplay, 7);
        Assert.Equal("AiExtractionDocument", refused.EntityName);
        Assert.Equal("7", refused.EntityId);
        Assert.Throws<InvalidOperationException>(() => AiAudit.Create((AiAuditAction)999, 7));
    }

    [Fact]
    public void DatabaseHasUniqueFilteredActiveGuardAndDuplicateLookupIndex()
    {
        using var db = Context();
        var model = db.GetService<IDesignTimeModel>().Model;
        var run = model.FindEntityType(typeof(AiExtractionRun))!;
        var active = Assert.Single(run.GetIndexes(), i =>
            i.Properties.Select(p => p.Name).SequenceEqual(["PolicyDocumentId"]));
        Assert.True(active.IsUnique);
        Assert.Equal("[State] = 'Running'", active.GetFilter());
        Assert.Contains(run.GetIndexes(), i => !i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(
                ["PolicyDocumentId", "Provider", "Model", "PromptVersion", "SourceFingerprint"]));
    }

    [Fact]
    public void ConsumptionTombstoneIsUniqueAndNotCascadeDeleted()
    {
        using var db = Context();
        var ledger = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AiAuthorizationConsumption))!;
        Assert.Equal("AiAuthorizationConsumptions", ledger.GetTableName());
        Assert.Equal("ApprovalHash", Assert.Single(ledger.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(64, ledger.FindProperty("ApprovalHash")!.GetMaxLength());
        Assert.Empty(ledger.GetForeignKeys());
        Assert.Contains(ledger.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(["RunId"]));
    }

    [Fact]
    public void MigrationOnlyAddsLedgerAndIndexesAndRollbackOnlyDropsThose()
    {
        using var db = Context();
        var migrator = db.GetService<IMigrator>();
        var up = migrator.GenerateScript(Previous, Current);
        var down = migrator.GenerateScript(Current, Previous);
        Assert.Contains("CREATE TABLE [AiAuthorizationConsumptions]", up);
        Assert.Contains("CREATE UNIQUE INDEX [IX_AiExtractionRuns_PolicyDocumentId]", up);
        Assert.Contains("WHERE [State] = 'Running'", up);
        Assert.Contains("CREATE UNIQUE INDEX [IX_AiAuthorizationConsumptions_RunId]", up);
        Assert.DoesNotContain("DROP TABLE", up);
        Assert.DoesNotContain("ALTER TABLE [PolicyDocuments]", up);
        Assert.Contains("DROP TABLE [AiAuthorizationConsumptions]", down);
        Assert.DoesNotContain("DROP TABLE [AiExtractionRuns]", down);
        Assert.Contains("DROP INDEX [IX_AiExtractionRuns_PolicyDocumentId]", down);
    }

    [Fact]
    public void IdempotentScriptAndSnapshotMatch()
    {
        using var db = Context();
        var script = db.GetService<IMigrator>().GenerateScript(Previous, Current,
            MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains(Current, script);
        Assert.Contains("__EFMigrationsHistory", script);
        Assert.Contains("AiAuthorizationConsumptions", script);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
