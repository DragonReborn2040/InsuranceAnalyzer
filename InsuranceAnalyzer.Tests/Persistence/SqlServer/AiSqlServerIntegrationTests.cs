using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Application.Documents;
using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Core.Entities.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using InsuranceAnalyzer.Infrastructure.Documents;
using InsuranceAnalyzer.Infrastructure.Persistence;
using InsuranceAnalyzer.Tests.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace InsuranceAnalyzer.Tests.Persistence.SqlServer;

// Every test uses its own migrated SQL Server database; no production config,
// real policy PDFs, OCR, HTTP clients, or real OpenAI provider is used.
[Trait("Category", "SqlServerIntegration")]
public sealed class AiSqlServerIntegrationTests
{
    private const string Text = "Example Life";
    private const string PreviousMigration = "20261222120000_AddAiExtractionPersistence";
    private const string CurrentMigration = "20261222180000_AddAiExtractionDurability";

    private sealed class Settings : IOptionsMonitor<AiExtractionOptions>
    {
        public AiExtractionOptions CurrentValue { get; } = new()
        {
            Enabled = true, Provider = "OpenAI", OpenAI = TestAiOptions.Authorized()
        };
        public Settings()
        {
            CurrentValue.OpenAI.Model = "synthetic-model";
            CurrentValue.OpenAI.ApiKey = "synthetic-key";
        }
        public AiExtractionOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AiExtractionOptions, string?> listener) => null;
    }

    private sealed class FakeProvider : IAiExecutionProviderFactory, IAiPolicyExtractionProvider
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public Func<AiPolicyExtractionRequest, CancellationToken, Task<AiPolicyExtractionResult>> Respond { get; set; }
            = (r, _) => Task.FromResult(Proposal(r.DocumentId));
        public IAiPolicyExtractionProvider Create(AiExtractionOptions settings) => this;
        public Task<AiPolicyExtractionResult> ExtractAsync(AiPolicyExtractionRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref calls);
            return Respond(request, cancellationToken);
        }
    }

    // Uses real, uniquely scoped local temp files, and optional deterministic failure
    // before deletion. No access to the application's configured storage directory.
    private sealed class TestStorage : IDocumentStorageService, IDisposable
    {
        private readonly string root = Directory.CreateTempSubdirectory("InsuranceAnalyzer-3E4-").FullName;
        public int Deletes { get; private set; }
        public bool FailDelete { get; set; }
        public Action? BeforeDelete { get; set; }
        public string GetPhysicalPath(string relativePath)
        {
            if (Path.GetFileName(relativePath) != relativePath) throw new InvalidOperationException();
            return Path.Combine(root, relativePath);
        }
        public async Task<string> SaveAsync(int policyId, string storedFileName, Stream content, CancellationToken cancellationToken = default)
        {
            await using var file = File.Create(GetPhysicalPath(storedFileName));
            await content.CopyToAsync(file, cancellationToken);
            return storedFileName;
        }
        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream?>(File.Exists(GetPhysicalPath(relativePath)) ? File.OpenRead(GetPhysicalPath(relativePath)) : null);
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Deletes++;
            BeforeDelete?.Invoke();
            if (FailDelete) throw new IOException("Synthetic failure before file removal.");
            File.Delete(GetPhysicalPath(relativePath));
            return Task.CompletedTask;
        }
        public void Dispose() => Directory.Delete(root, recursive: true);
    }

    private static PolicyDocumentService Documents(SqlServerTestDatabase db, TestStorage? storage = null)
        => new(db, storage!, null!, Options.Create(new DocumentStorageOptions()),
            NullLogger<PolicyDocumentService>.Instance, new AiExecutionGate());

    private static IAiPersistedExtractionService Service(SqlServerTestDatabase db, FakeProvider provider)
        => new AiPersistedExtractionService(new AiExtractionOrchestrator(new AiInputPreparationService(Documents(db)),
            new Settings(), provider, new AiExecutionGate()), new AiRunStore(db));

    private static AiPolicyExtractionResult Proposal(int id) => new(id, "OpenAI", AiExtractionStatus.Completed,
        new(null, AiValueStatus.Missing), new(Text, AiValueStatus.Extracted, Sources: [new(1, Text)]),
        new(null, AiValueStatus.Missing), [], [], [], [], Usage: new(new(100, 20, null, 120), 0.01m, 0.001m));

    private static async Task<int> SeedAsync(SqlServerTestDatabase fixture, TestStorage? storage = null)
    {
        await using var db = fixture.CreateDbContext();
        var file = Guid.NewGuid().ToString("N") + ".pdf";
        if (storage is not null)
            await File.WriteAllTextAsync(storage.GetPhysicalPath(file), "%PDF- synthetic deletion fixture");
        var policy = new InsurancePolicy { PolicyNumber = "TEST-" + Guid.NewGuid().ToString("N"), PolicyholderName = "Synthetic Holder" };
        var document = new PolicyDocument
        {
            InsurancePolicy = policy, OriginalFileName = "synthetic.pdf", StoredFileName = file,
            StoragePath = file, FileSizeBytes = 100, ProcessingStatus = "Completed", PageCount = 1,
            ExtractedText = Text,
            Pages = [new PolicyDocumentPage { PageNumber = 1, ExtractionSource = "PdfPig",
                ExtractedText = Text, CharacterCount = Text.Length, AlphanumericCount = Text.Count(char.IsLetterOrDigit),
                QualityStatus = "Good" }]
        };
        db.PolicyDocuments.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    private static async Task<AiPersistedAuthorization> ApproveAsync(IAiPersistedExtractionService service, int id,
        Guid? approvalId = null, bool repeat = false)
    {
        var preview = await service.PrepareAsync(id);
        Assert.Equal(AiOrchestrationOutcome.Ready, preview.Outcome);
        return new()
        {
            ApprovalId = approvalId ?? Guid.NewGuid(), AllowReextraction = repeat,
            Fingerprint = preview.Preview!.Fingerprint, AuthorizedBy = "synthetic", ConsentVersion = "test",
            AuthorizedUtc = DateTime.UtcNow.AddMinutes(-1), ExpiresUtc = DateTime.UtcNow.AddMinutes(5)
        };
    }

    private static async Task<AiRunStart> StartDataAsync(SqlServerTestDatabase fixture, int id,
        AiPersistedAuthorization approval)
    {
        var prepared = await new AiInputPreparationService(Documents(fixture)).PrepareAsync(id);
        return new(id, "OpenAI", "synthetic-model", PolicyExtractionPrompt.Version,
            prepared.Request!.SourceFingerprint!, prepared.Eligibility, approval, 0.01m);
    }

    private static async Task ChangePageAsync(SqlServerTestDatabase fixture, int id)
    {
        await using var db = fixture.CreateDbContext();
        var page = await db.PolicyDocumentPages.SingleAsync(x => x.PolicyDocumentId == id);
        page.ExtractedText = "Changed synthetic page";
        page.CharacterCount = page.ExtractedText.Length;
        page.AlphanumericCount = page.ExtractedText.Count(char.IsLetterOrDigit);
        await db.SaveChangesAsync();
    }

    private static async Task<string> FileNameAsync(SqlServerTestDatabase fixture, int id)
    {
        await using var db = fixture.CreateDbContext();
        return await db.PolicyDocuments.Where(x => x.Id == id).Select(x => x.StoragePath).SingleAsync();
    }

    private static async Task RejectAuditAsync(SqlServerTestDatabase fixture, string action)
    {
        // Only literal allowlisted actions from these tests, never external data.
        var sql = action switch
        {
            "RunStarted" => "ALTER TABLE dbo.AuditLogs ADD CONSTRAINT CK_Test_RejectAudit CHECK ([Action] <> 'RunStarted')",
            "RunFinished" => "ALTER TABLE dbo.AuditLogs ADD CONSTRAINT CK_Test_RejectAudit CHECK ([Action] <> 'RunFinished')",
            "DocumentAiHistoryDeleted" => "ALTER TABLE dbo.AuditLogs ADD CONSTRAINT CK_Test_RejectAudit CHECK ([Action] <> 'DocumentAiHistoryDeleted')",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        await using var db = fixture.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    [SqlServerFact]
    public async Task MigrationsApplyRollbackAndReapplyOnDisposableDatabase()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        await using var db = fixture.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        Assert.Equal(CurrentMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.False(db.Database.HasPendingModelChanges());
        await migrator.MigrateAsync(PreviousMigration);
        Assert.Equal(PreviousMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.True(await db.PolicyDocuments.AnyAsync(x => x.Id == id));
        await migrator.MigrateAsync(CurrentMigration);
        Assert.Equal(CurrentMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Empty(await db.AiAuthorizationConsumptions.ToListAsync());
        Assert.True(await db.PolicyDocuments.AnyAsync(x => x.Id == id));
    }

    [SqlServerFact]
    public async Task ConfirmedStartAndFinalizationPersistProposalEvidenceUsageAndAudit()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var provider = new FakeProvider();
        var service = Service(fixture, provider);
        var approval = await ApproveAsync(service, id);
        bool committedBeforeCall = false;
        provider.Respond = async (r, _) =>
        {
            await using var during = fixture.CreateDbContext();
            var run = await during.AiExtractionRuns.SingleAsync();
            committedBeforeCall = run.State == "Running" && await during.AiAuthorizationConsumptions.AnyAsync()
                && await during.AiUsageDiagnostics.AnyAsync() && !await during.AiExtractionResults.AnyAsync();
            return Proposal(r.DocumentId);
        };
        var result = await service.ExecuteAsync(id, approval);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, result.Result.Outcome);
        Assert.True(committedBeforeCall);
        Assert.Equal(1, provider.Calls);
        await using var db = fixture.CreateDbContext();
        var run = await db.AiExtractionRuns.SingleAsync();
        Assert.Equal(result.RunId, run.Id);
        Assert.Equal("Finished", run.State);
        Assert.Equal("Succeeded", run.Outcome);
        Assert.Equal(8, run.RowVersion.Length);
        var proposal = await db.AiExtractionResults.SingleAsync();
        Assert.True(proposal.QualityReviewPerformed);
        Assert.Null(AiProposalJson.Decode(proposal.ContractVersion, proposal.ProposalJson).Usage);
        Assert.Equal("InsurerName", (await db.AiSourceEvidence.SingleAsync()).FieldPath);
        Assert.Equal(120, (await db.AiUsageDiagnostics.SingleAsync()).TotalTokens);
        Assert.Equal(AiDurability.ApprovalHash(approval.ApprovalId), (await db.AiAuthorizationConsumptions.SingleAsync()).ApprovalHash);
        Assert.Equal(new[] { "ApprovalConsumed", "RunFinished", "RunStarted" },
            (await db.AuditLogs.Select(x => x.Action).ToArrayAsync()).OrderBy(x => x).ToArray());
        foreach (var audit in await db.AuditLogs.ToListAsync())
        {
            using var json = System.Text.Json.JsonDocument.Parse(audit.DetailsJson!);
            Assert.Equal(new[] { "DocumentId", "FailureKind", "Outcome", "RunId" },
                json.RootElement.EnumerateObject().Select(x => x.Name).OrderBy(x => x).ToArray());
        }
        Assert.Empty(await db.PolicyBenefits.ToListAsync());
        Assert.Empty(await db.PolicyClauses.ToListAsync());
    }

    [SqlServerFact]
    public async Task IndependentGatesRefuseConcurrentExtractionAndDeletion()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var file = await FileNameAsync(fixture, id);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeProvider { Respond = async (r, _) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return Proposal(r.DocumentId);
        }};
        var second = new FakeProvider();
        var service1 = Service(fixture, first);
        var service2 = Service(fixture, second);
        var approval1 = await ApproveAsync(service1, id);
        var approval2 = await ApproveAsync(service2, id, repeat: true);
        var task = service1.ExecuteAsync(id, approval1);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var blocked = await service2.ExecuteAsync(id, approval2);
            Assert.Equal(AiPersistedRefusalReason.DocumentBusy, blocked.RefusalReason);
            Assert.Null(blocked.RunId);
            Assert.Equal(0, second.Calls);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Documents(fixture, storage).DeleteAsync(id));
            Assert.Equal(0, storage.Deletes);
            Assert.True(File.Exists(storage.GetPhysicalPath(file)));
        }
        finally
        {
            release.TrySetResult();
            await task;
        }
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await task).Result.Outcome);
    }

    [SqlServerFact]
    public async Task ApplicationLockContentionBlocksAdmissionAndDeletionBeforeMutation()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var service = Service(fixture, new FakeProvider());
        var start = await StartDataAsync(fixture, id, await ApproveAsync(service, id));
        await using var owner = fixture.CreateDbContext();
        await using var tx = await owner.Database.BeginTransactionAsync();
        Assert.True(await AiDatabaseLock.TryAcquireAsync(owner, AiDatabaseLock.DocumentResource(id), 0, default));
        var rejection = await Assert.ThrowsAsync<AiAdmissionRejectedException>(() => new AiRunStore(fixture).StartAsync(start, default));
        Assert.Equal(AiPersistedRefusalReason.DocumentBusy, rejection.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Documents(fixture, storage).DeleteAsync(id));
        Assert.Equal(0, storage.Deletes);
        await tx.RollbackAsync();
        Assert.NotNull(await new AiRunStore(fixture).StartAsync(start, default));
    }

    [SqlServerFact]
    public async Task ApprovalLockCoordinatesDifferentDocuments()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var a = await SeedAsync(fixture);
        var b = await SeedAsync(fixture);
        var service = Service(fixture, new FakeProvider());
        var approvalA = await ApproveAsync(service, a);
        var approvalB = await ApproveAsync(service, b, approvalA.ApprovalId);
        var startB = await StartDataAsync(fixture, b, approvalB);
        await using var owner = fixture.CreateDbContext();
        await using var tx = await owner.Database.BeginTransactionAsync();
        Assert.True(await AiDatabaseLock.TryAcquireAsync(owner, AiDatabaseLock.DocumentResource(a), 0, default));
        Assert.True(await AiDatabaseLock.TryAcquireAsync(owner,
            AiDatabaseLock.ApprovalResource(AiDurability.ApprovalHash(approvalA.ApprovalId)), 0, default));
        var rejected = await Assert.ThrowsAsync<AiAdmissionRejectedException>(() => new AiRunStore(fixture).StartAsync(startB, default));
        Assert.Equal(AiPersistedRefusalReason.DocumentBusy, rejected.Reason);
        await tx.RollbackAsync();
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await service.ExecuteAsync(a, approvalA)).Result.Outcome);
        var replay = await Assert.ThrowsAsync<AiAdmissionRejectedException>(() => new AiRunStore(fixture).StartAsync(startB, default));
        Assert.Equal(AiPersistedRefusalReason.ApprovalAlreadyConsumed, replay.Reason);
    }

    [SqlServerFact]
    public async Task DuplicateReplayAndExplicitRepeatAcrossFreshServices()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var a = await SeedAsync(fixture);
        var b = await SeedAsync(fixture);
        var first = Service(fixture, new FakeProvider());
        var approval = await ApproveAsync(first, a);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await first.ExecuteAsync(a, approval)).Result.Outcome);
        var fake = new FakeProvider();
        var second = Service(fixture, fake);
        Assert.Equal(AiPersistedRefusalReason.ApprovalAlreadyConsumed, (await second.ExecuteAsync(a, approval)).RefusalReason);
        var otherDocumentApproval = await ApproveAsync(second, b, approval.ApprovalId);
        Assert.Equal(AiPersistedRefusalReason.ApprovalAlreadyConsumed,
            (await second.ExecuteAsync(b, otherDocumentApproval)).RefusalReason);
        Assert.Equal(AiPersistedRefusalReason.DuplicateAttempt,
            (await second.ExecuteAsync(a, await ApproveAsync(second, a))).RefusalReason);
        Assert.Equal(0, fake.Calls);
        Assert.Equal(AiOrchestrationOutcome.Succeeded,
            (await second.ExecuteAsync(a, await ApproveAsync(second, a, repeat: true))).Result.Outcome);
        Assert.Equal(1, fake.Calls);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(2, await db.AiExtractionRuns.CountAsync());
        Assert.Equal(2, await db.AiAuthorizationConsumptions.CountAsync());
        Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.Action == "AdmissionReplay"));
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "AdmissionDuplicate").ToListAsync());
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "ReextractionStarted").ToListAsync());
    }

    [SqlServerFact]
    public async Task SourceChangesBeforeStartAndAfterProviderPreventProposal()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var fake = new FakeProvider();
        var service = Service(fixture, fake);
        var start = await StartDataAsync(fixture, id, await ApproveAsync(service, id));
        await ChangePageAsync(fixture, id);
        Assert.Null(await new AiRunStore(fixture).StartAsync(start, default));
        await using (var db = fixture.CreateDbContext())
        {
            Assert.Empty(await db.AiExtractionRuns.ToListAsync());
            Assert.Empty(await db.AiAuthorizationConsumptions.ToListAsync());
            Assert.Single(await db.AuditLogs.Where(x => x.Action == "AdmissionSourceChanged").ToListAsync());
        }
        fake.Respond = async (r, _) =>
        {
            // A source change that does not require a particular UI.
            await using var db = fixture.CreateDbContext();
            var page = await db.PolicyDocumentPages.SingleAsync(x => x.PolicyDocumentId == id);
            page.ExtractedText += " again";
            await db.SaveChangesAsync();
            return Proposal(r.DocumentId) with { InsurerName = new("Changed synthetic page", AiValueStatus.Extracted,
                Sources: [new(1, "Changed synthetic page")]) };
        };
        var result = await service.ExecuteAsync(id, await ApproveAsync(service, id));
        Assert.Equal(AiOrchestrationOutcome.StalePreparation, result.Result.Outcome);
        Assert.Null(result.Result.Result);
        await using var verify = fixture.CreateDbContext();
        Assert.Empty(await verify.AiExtractionResults.ToListAsync());
        Assert.Equal("StalePreparation", (await verify.AiExtractionRuns.SingleAsync()).Outcome);
        Assert.Equal(120, (await verify.AiUsageDiagnostics.SingleAsync()).TotalTokens);
    }

    [SqlServerFact]
    public async Task CancellationPersistsTerminalStateAndConsumptionWithoutProposal()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        using var cts = new CancellationTokenSource();
        var fake = new FakeProvider { Respond = (r, _) =>
        {
            cts.Cancel();
            return Task.FromResult(Proposal(r.DocumentId));
        }};
        var service = Service(fixture, fake);
        var approval = await ApproveAsync(service, id);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(id, approval, cts.Token));
        await using var db = fixture.CreateDbContext();
        Assert.Equal("Cancelled", (await db.AiExtractionRuns.SingleAsync()).State);
        Assert.Equal(120, (await db.AiUsageDiagnostics.SingleAsync()).TotalTokens);
        Assert.Single(await db.AiAuthorizationConsumptions.ToListAsync());
        Assert.Empty(await db.AiExtractionResults.ToListAsync());
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "RunCancelled").ToListAsync());
    }

    [SqlServerFact]
    public async Task InterruptedRecoveryRequiresFreshRowVersionAndNewRepeatApproval()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var fake = new FakeProvider();
        var service = Service(fixture, fake);
        var approval = await ApproveAsync(service, id);
        var store = new AiRunStore(fixture);
        var handle = (await store.StartAsync(await StartDataAsync(fixture, id, approval), default))!;
        byte[] version;
        await using (var db = fixture.CreateDbContext())
        {
            var run = await db.AiExtractionRuns.SingleAsync();
            run.CreatedUtc = DateTime.UtcNow.AddHours(-3);
            run.StartedUtc = run.CreatedUtc;
            await db.SaveChangesAsync();
            version = run.RowVersion.ToArray();
        }
        var recovery = new AiInterruptedRunRecoveryService(fixture, new AiExecutionGate());
        AiInterruptedRunRecoveryRequest Request(byte[] rowVersion) => new()
        {
            DocumentId = id, RunId = handle.Id, ExpectedRowVersion = rowVersion, ConfirmedNoActiveWorker = true
        };
        Assert.Equal(AiRecoveryOutcome.NotRecoverable, await recovery.RecoverAsync(Request(handle.RowVersion)));
        await Assert.ThrowsAsync<AiPersistenceException>(() => store.CancelAsync(handle, null, default));
        Assert.Equal(AiRecoveryOutcome.Recovered, await recovery.RecoverAsync(Request(version)));
        Assert.Equal(AiRecoveryOutcome.NotRecoverable, await recovery.RecoverAsync(Request(version)));
        Assert.Equal(0, fake.Calls);
        Assert.Equal(AiPersistedRefusalReason.ApprovalAlreadyConsumed, (await service.ExecuteAsync(id, approval)).RefusalReason);
        Assert.Equal(AiPersistedRefusalReason.DuplicateAttempt, (await service.ExecuteAsync(id, await ApproveAsync(service, id))).RefusalReason);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await service.ExecuteAsync(id, await ApproveAsync(service, id, repeat: true))).Result.Outcome);
        await using var verify = fixture.CreateDbContext();
        var recovered = await verify.AiExtractionRuns.SingleAsync(x => x.Id == handle.Id);
        Assert.Equal("Failed", recovered.Outcome);
        Assert.Equal("Unexpected", recovered.FailureKind);
        Assert.Equal(2, await verify.AiAuthorizationConsumptions.CountAsync());
        Assert.Single(await verify.AuditLogs.Where(x => x.Action == "InterruptedRunRecovered").ToListAsync());
    }

    [SqlServerFact]
    public async Task FailedStartRollsBackRunAuthorizationConsumptionUsageAndAudit()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var fake = new FakeProvider();
        var service = Service(fixture, fake);
        var approval = await ApproveAsync(service, id);
        await RejectAuditAsync(fixture, "RunStarted");
        await Assert.ThrowsAsync<AiPersistenceException>(() => service.ExecuteAsync(id, approval));
        Assert.Equal(0, fake.Calls);
        await using var db = fixture.CreateDbContext();
        Assert.Empty(await db.AiExtractionRuns.ToListAsync());
        Assert.Empty(await db.AiExtractionAuthorizations.ToListAsync());
        Assert.Empty(await db.AiAuthorizationConsumptions.ToListAsync());
        Assert.Empty(await db.AiUsageDiagnostics.ToListAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.AuditLogs DROP CONSTRAINT CK_Test_RejectAudit");
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await service.ExecuteAsync(id, approval)).Result.Outcome);
        Assert.Equal(1, fake.Calls);
    }

    [SqlServerFact]
    public async Task FailedTerminalRollsBackReviewAggregateAndLeavesCommittedStart()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var store = new AiRunStore(fixture);
        var service = Service(fixture, new FakeProvider());
        var handle = (await store.StartAsync(await StartDataAsync(fixture, id, await ApproveAsync(service, id)), default))!;
        var proposal = Proposal(id) with { Status = AiExtractionStatus.NeedsReview };
        var response = new AiOrchestrationResult(AiOrchestrationOutcome.RequiresReview, AiInputEligibility.Ready,
            proposal, proposal.Usage, QualityReviewFlags: [new(AiQualityReviewCode.LiteralValueNotSupported, "InsurerName", [1])]);
        await RejectAuditAsync(fixture, "RunFinished");
        await Assert.ThrowsAsync<AiPersistenceException>(() => store.CompleteAsync(handle, response, default));
        await using (var db = fixture.CreateDbContext())
        {
            Assert.Equal("Running", (await db.AiExtractionRuns.SingleAsync()).State);
            Assert.Empty(await db.AiExtractionResults.ToListAsync());
            Assert.Empty(await db.AiSourceEvidence.ToListAsync());
            Assert.Empty(await db.AiQualityReviewFlags.ToListAsync());
            Assert.Null((await db.AiUsageDiagnostics.SingleAsync()).TotalTokens);
            Assert.Single(await db.AiAuthorizationConsumptions.ToListAsync());
            Assert.Equal(2, await db.AuditLogs.CountAsync());
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.AuditLogs DROP CONSTRAINT CK_Test_RejectAudit");
        }
        // Test-only deterministic failure before commit; explicitly complete local
        // persistence with the same result, never retry an external provider.
        Assert.Equal(AiOrchestrationOutcome.RequiresReview, (await store.CompleteAsync(handle, response, default)).Outcome);
        await using var verify = fixture.CreateDbContext();
        Assert.Single(await verify.AiExtractionResults.ToListAsync());
        Assert.Single(await verify.AiSourceEvidence.ToListAsync());
        Assert.Equal("[1]", (await verify.AiQualityReviewFlags.SingleAsync()).PageNumbersJson);
    }

    [SqlServerFact]
    public async Task DatabaseUniqueConstraintsRejectBypassingAdmission()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var now = DateTime.UtcNow;
        await using var db = fixture.CreateDbContext();
        AiExtractionRun Run() => new() { PolicyDocumentId = id, Provider = "Mock", State = "Running",
            CreatedUtc = now, StartedUtc = now };
        db.AiExtractionRuns.Add(Run());
        await db.SaveChangesAsync();
        db.AiExtractionRuns.Add(Run());
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Single(await db.AiExtractionRuns.ToListAsync());
        var hash = new string('A', 64);
        db.AiAuthorizationConsumptions.Add(new() { ApprovalHash = hash, RunId = 1, ConsumedUtc = now });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        db.AiAuthorizationConsumptions.Add(new() { ApprovalHash = hash, RunId = 2, ConsumedUtc = now });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.AiAuthorizationConsumptions.Add(new() { ApprovalHash = new string('B', 64), RunId = 1, ConsumedUtc = now });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [SqlServerFact]
    public async Task DeletionCascadesDetailsButRetainsConsumptionAndAudit()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var file = await FileNameAsync(fixture, id);
        var service = Service(fixture, new FakeProvider());
        var approval = await ApproveAsync(service, id);
        var store = new AiRunStore(fixture);
        var handle = (await store.StartAsync(await StartDataAsync(fixture, id, approval), default))!;
        var proposal = Proposal(id) with { Status = AiExtractionStatus.NeedsReview };
        var response = new AiOrchestrationResult(AiOrchestrationOutcome.RequiresReview, AiInputEligibility.Ready,
            proposal, proposal.Usage, QualityReviewFlags: [new(AiQualityReviewCode.LiteralValueNotSupported, "InsurerName", [1])]);
        Assert.Equal(AiOrchestrationOutcome.RequiresReview, (await store.CompleteAsync(handle, response, default)).Outcome);
        await Documents(fixture, storage).DeleteAsync(id);
        Assert.False(File.Exists(storage.GetPhysicalPath(file)));
        await using var db = fixture.CreateDbContext();
        Assert.Empty(await db.PolicyDocuments.ToListAsync());
        Assert.Empty(await db.PolicyDocumentPages.ToListAsync());
        Assert.Empty(await db.AiExtractionRuns.ToListAsync());
        Assert.Empty(await db.AiExtractionAuthorizations.ToListAsync());
        Assert.Empty(await db.AiExtractionResults.ToListAsync());
        Assert.Empty(await db.AiSourceEvidence.ToListAsync());
        Assert.Empty(await db.AiQualityReviewFlags.ToListAsync());
        Assert.Empty(await db.AiUsageDiagnostics.ToListAsync());
        Assert.Single(await db.InsurancePolicies.ToListAsync());
        Assert.Equal(AiDurability.ApprovalHash(approval.ApprovalId), (await db.AiAuthorizationConsumptions.SingleAsync()).ApprovalHash);
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "DocumentAiHistoryDeleted").ToListAsync());
        var nextId = await SeedAsync(fixture);
        var freshFake = new FakeProvider();
        var next = Service(fixture, freshFake);
        var replay = await next.ExecuteAsync(nextId, await ApproveAsync(next, nextId, approval.ApprovalId));
        Assert.Equal(AiPersistedRefusalReason.ApprovalAlreadyConsumed, replay.RefusalReason);
        Assert.Equal(0, freshFake.Calls);
    }

    [SqlServerFact]
    public async Task SqlDeleteFailureNeverTouchesFileAndStorageFailureRollsBackSql()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var file = await FileNameAsync(fixture, id);
        var service = Service(fixture, new FakeProvider());
        await service.ExecuteAsync(id, await ApproveAsync(service, id));
        await RejectAuditAsync(fixture, "DocumentAiHistoryDeleted");
        var documents = Documents(fixture, storage);
        await Assert.ThrowsAsync<DbUpdateException>(() => documents.DeleteAsync(id));
        Assert.Equal(0, storage.Deletes);
        Assert.True(File.Exists(storage.GetPhysicalPath(file)));
        await using (var db = fixture.CreateDbContext())
        {
            Assert.Single(await db.PolicyDocuments.ToListAsync());
            Assert.Single(await db.AiExtractionResults.ToListAsync());
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.AuditLogs DROP CONSTRAINT CK_Test_RejectAudit");
        }
        storage.FailDelete = true;
        await Assert.ThrowsAsync<IOException>(() => documents.DeleteAsync(id));
        Assert.True(File.Exists(storage.GetPhysicalPath(file)));
        await using (var db = fixture.CreateDbContext())
        {
            Assert.Single(await db.PolicyDocuments.ToListAsync());
            Assert.Single(await db.AiExtractionResults.ToListAsync());
            Assert.Empty(await db.AuditLogs.Where(x => x.Action == "DocumentAiHistoryDeleted").ToListAsync());
        }
        storage.FailDelete = false;
        await documents.DeleteAsync(id);
        Assert.False(File.Exists(storage.GetPhysicalPath(file)));
    }

    [SqlServerFact]
    public async Task MockRunPersistsOnlyMetadataAndRejectsDuplicate()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        var id = await SeedAsync(fixture);
        var prepared = await new AiInputPreparationService(Documents(fixture)).PrepareAsync(id);
        var start = new AiRunStart(id, "Mock", null, null, prepared.Request!.SourceFingerprint!,
            prepared.Eligibility, null, null);
        var store = new AiRunStore(fixture);
        var handle = (await store.StartAsync(start, default))!;
        var response = new AiOrchestrationResult(AiOrchestrationOutcome.MockCompleted, prepared.Eligibility);
        Assert.Equal(AiOrchestrationOutcome.MockCompleted, (await store.CompleteAsync(handle, response, default)).Outcome);
        var duplicate = await Assert.ThrowsAsync<AiAdmissionRejectedException>(() => store.StartAsync(start, default));
        Assert.Equal(AiPersistedRefusalReason.DuplicateAttempt, duplicate.Reason);
        await using var db = fixture.CreateDbContext();
        Assert.Equal("MockCompleted", (await db.AiExtractionRuns.SingleAsync()).Outcome);
        Assert.Empty(await db.AiExtractionResults.ToListAsync());
        Assert.Empty(await db.AiExtractionAuthorizations.ToListAsync());
        Assert.Empty(await db.AiAuthorizationConsumptions.ToListAsync());
        Assert.Empty(await db.AiUsageDiagnostics.ToListAsync());
    }

    [SqlServerFact]
    public async Task DisabledExecutionAndOrdinaryDeletionDoNotWriteAiMetadata()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var settings = new Settings();
        settings.CurrentValue.Enabled = false;
        var fake = new FakeProvider();
        var service = new AiPersistedExtractionService(new AiExtractionOrchestrator(
            new AiInputPreparationService(Documents(fixture)), settings, fake, new AiExecutionGate()), new AiRunStore(fixture));
        Assert.Equal(AiOrchestrationOutcome.Disabled, (await service.ExecuteAsync(id)).Result.Outcome);
        Assert.Equal(0, fake.Calls);
        await Documents(fixture, storage).DeleteAsync(id);
        await using var db = fixture.CreateDbContext();
        Assert.Empty(await db.AiExtractionRuns.ToListAsync());
        Assert.Empty(await db.AiAuthorizationConsumptions.ToListAsync());
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    [SqlServerFact]
    public async Task CancellationDuringFileRemovalDoesNotCancelCommit()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync();
        using var storage = new TestStorage();
        var id = await SeedAsync(fixture, storage);
        var file = await FileNameAsync(fixture, id);
        using var cts = new CancellationTokenSource();
        storage.BeforeDelete = cts.Cancel;
        await Documents(fixture, storage).DeleteAsync(id, cts.Token);
        Assert.False(File.Exists(storage.GetPhysicalPath(file)));
        await using var db = fixture.CreateDbContext();
        Assert.Empty(await db.PolicyDocuments.ToListAsync());
    }
}
