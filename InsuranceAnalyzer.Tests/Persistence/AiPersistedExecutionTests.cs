using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using InsuranceAnalyzer.Infrastructure.Documents;
using InsuranceAnalyzer.Infrastructure.Persistence;
using InsuranceAnalyzer.Tests.Ai;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InsuranceAnalyzer.Tests.Persistence;

public sealed class AiPersistedExecutionTests
{
    private const string Digest = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static AiField<T> Missing<T>() => new(default, AiValueStatus.Missing);
    private static AiPolicyExtractionResult Proposal() => new(7, "OpenAI", AiExtractionStatus.Completed,
        Missing<string>(), new("Example Life", AiValueStatus.Extracted, Sources: [new(1, "Example Life")]),
        Missing<int?>(), [], [], [], [], Usage: new(new(100, 20, null, 120), 0.01m, 0.001m));

    private sealed class Reader : IAiInputPreparationService
    {
        public AiInputPreparationResult Current { get; set; } = new(AiInputEligibility.Ready,
            new(7, [new(1, "Example Life", "Good", "PdfPig")], SourceFingerprint: Digest), 1);
        public int Calls { get; private set; }
        public Task<AiInputPreparationResult> PrepareAsync(int documentId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Current);
        }
    }

    private sealed class Monitor : IOptionsMonitor<AiExtractionOptions>
    {
        public AiExtractionOptions CurrentValue { get; set; } = new()
        {
            Enabled = true, Provider = "OpenAI", OpenAI = TestAiOptions.Authorized()
        };
        public AiExtractionOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AiExtractionOptions, string?> listener) => null;
    }

    private sealed class Factory : IAiExecutionProviderFactory
    {
        public int Calls { get; private set; }
        public Func<AiPolicyExtractionRequest, CancellationToken, Task<AiPolicyExtractionResult>> Respond { get; set; }
            = (_, _) => Task.FromResult(Proposal());
        public IAiPolicyExtractionProvider Create(AiExtractionOptions settings)
        {
            Calls++;
            return settings.Provider == "Mock" ? new MockAiPolicyExtractionProvider() : new Provider(this);
        }
        private sealed class Provider(Factory factory) : IAiPolicyExtractionProvider
        {
            public Task<AiPolicyExtractionResult> ExtractAsync(AiPolicyExtractionRequest request,
                CancellationToken cancellationToken = default) => factory.Respond(request, cancellationToken);
        }
    }

    // Deliberately not an EF InMemory substitute. Tests exercise control flow
    // with a fake boundary; SQL transactions are integration-tested in 3E.4.
    private sealed class Store : IAiRunStore
    {
        public int Starts, Completes, Cancels;
        public AiRunStart? Start { get; private set; }
        public AiOrchestrationResult? Completed { get; private set; }
        public AiUsageDiagnostics? CancelledUsage { get; private set; }
        public bool FailStart, FailComplete, FailCancel, StaleStart, StaleFinish;
        public AiPersistedRefusalReason? Refusal { get; set; }
        public Action? AfterStart { get; set; }
        public Func<Task>? BeforeComplete { get; set; }

        public Task<AiRunHandle?> StartAsync(AiRunStart start, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Starts++;
            Start = start;
            if (FailStart) throw new AiPersistenceException(null);
            if (Refusal is { } reason) throw new AiAdmissionRejectedException(reason);
            if (StaleStart) return Task.FromResult<AiRunHandle?>(null);
            AfterStart?.Invoke();
            return Task.FromResult<AiRunHandle?>(new(17, start.DocumentId, start.Provider, start.SourceFingerprint, [1]));
        }

        public async Task<AiOrchestrationResult> CompleteAsync(AiRunHandle handle,
            AiOrchestrationResult result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Completes++;
            if (BeforeComplete is not null) await BeforeComplete();
            if (FailComplete) throw new AiPersistenceException(handle.Id);
            Completed = StaleFinish
                ? new(AiOrchestrationOutcome.StalePreparation, result.Eligibility,
                    Usage: result.Usage, Failure: AiFailureKind.StalePreparation)
                : result;
            return Completed;
        }

        public Task CancelAsync(AiRunHandle handle, AiUsageDiagnostics? usage, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Cancels++;
            if (FailCancel) throw new AiPersistenceException(handle.Id);
            CancelledUsage = usage;
            return Task.CompletedTask;
        }
    }

    private sealed class Fixture
    {
        public Reader Reader { get; } = new();
        public Monitor Options { get; } = new();
        public Factory Factory { get; } = new();
        public Store Store { get; } = new();
        public AiExecutionGate Gate { get; } = new();
        public AiExtractionOrchestrator Orchestrator { get; }
        public IAiPersistedExtractionService Service { get; }
        public Fixture()
        {
            Options.CurrentValue.OpenAI.Model = "synthetic-model";
            Options.CurrentValue.OpenAI.ApiKey = "synthetic-key";
            Orchestrator = new(Reader, Options, Factory, Gate);
            Service = new AiPersistedExtractionService(Orchestrator, Store);
        }

        public async Task<AiPersistedAuthorization> Approve(bool expired = false, string actor = "local-test-actor", Guid? approvalId = null,
            bool reextract = false)
        {
            var prepared = await Service.PrepareAsync(7);
            Assert.Equal(AiOrchestrationOutcome.Ready, prepared.Outcome);
            return new()
            {
                ApprovalId = approvalId ?? Guid.NewGuid(), AllowReextraction = reextract, Fingerprint = prepared.Preview!.Fingerprint, AuthorizedBy = actor, ConsentVersion = "v1",
                AuthorizedUtc = DateTime.UtcNow.AddMinutes(-2),
                ExpiresUtc = DateTime.UtcNow.AddMinutes(expired ? -1 : 5)
            };
        }
    }

    [Fact]
    public async Task DisabledDoesNotReadOrWriteOrInvokeProvider()
    {
        var f = new Fixture();
        f.Options.CurrentValue.Enabled = false;
        var result = await f.Service.ExecuteAsync(7);
        Assert.Null(result.RunId);
        Assert.Equal(AiOrchestrationOutcome.Disabled, result.Result.Outcome);
        Assert.Equal(0, f.Reader.Calls);
        Assert.Equal(0, f.Store.Starts);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task MissingApprovalDoesNotStartRun()
    {
        var f = new Fixture();
        var result = await f.Service.ExecuteAsync(7);
        Assert.Equal(AiOrchestrationOutcome.AuthorizationRequired, result.Result.Outcome);
        Assert.Null(result.RunId);
        Assert.Equal(0, f.Store.Starts);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Theory]
    [InlineData(true, "actor")]
    [InlineData(false, "")]
    public async Task InvalidOrExpiredApprovalNeverStartsRun(bool expired, string actor)
    {
        var f = new Fixture();
        var approval = await f.Approve(expired, actor);
        var result = await f.Service.ExecuteAsync(7, approval);
        Assert.Null(result.RunId);
        Assert.Equal(AiOrchestrationOutcome.AuthorizationRequired, result.Result.Outcome);
        Assert.Equal(0, f.Store.Starts);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task StartOccursBeforeProviderAndCompletionAfterIt()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Factory.Respond = (request, _) =>
        {
            Assert.Equal(1, f.Store.Starts);
            Assert.Equal(0, f.Store.Completes);
            Assert.Equal(approval.Fingerprint, request.AuthorizedFingerprint);
            return Task.FromResult(Proposal());
        };
        var persisted = await f.Service.ExecuteAsync(7, approval);
        Assert.Equal(17L, persisted.RunId);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, persisted.Result.Outcome);
        Assert.Equal(1, f.Store.Completes);
        Assert.Equal(Digest, f.Store.Start!.SourceFingerprint);
        Assert.Equal("synthetic-model", f.Store.Start.Model);
        Assert.Equal(PolicyExtractionPrompt.Version, f.Store.Start.PromptVersion);
        Assert.NotNull(f.Store.Start.Estimate);
        Assert.NotNull(f.Store.Completed!.QualityReviewFlags);
    }

    [Fact]
    public async Task MockRunHasNoApprovalOrUsageOrRealProposal()
    {
        var f = new Fixture();
        f.Options.CurrentValue.Provider = "Mock";
        var result = await f.Service.ExecuteAsync(7);
        Assert.Equal(AiOrchestrationOutcome.MockCompleted, result.Result.Outcome);
        Assert.Equal(17L, result.RunId);
        Assert.Null(f.Store.Start!.Authorization);
        Assert.Null(f.Store.Start.Estimate);
        var handle = new AiRunHandle(17, 7, "Mock", Digest, [1]);
        Assert.Null(AiRunMapping.Proposal(handle, result.Result, f.Reader.Current.Request!).Proposal);
    }

    [Fact]
    public async Task ChangedSourceAtStartRefusesProvider()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Store.StaleStart = true;
        var result = await f.Service.ExecuteAsync(7, approval);
        Assert.Null(result.RunId);
        Assert.Equal(AiOrchestrationOutcome.StalePreparation, result.Result.Outcome);
        Assert.Equal(0, f.Factory.Calls);
        Assert.Equal(0, f.Store.Completes);
    }

    [Fact]
    public async Task ChangedSourceAtFinishWithholdsProposalAndKeepsUsage()
    {
        var f = new Fixture();
        f.Store.StaleFinish = true;
        var result = await f.Service.ExecuteAsync(7, await f.Approve());
        Assert.Equal(17L, result.RunId);
        Assert.Equal(AiOrchestrationOutcome.StalePreparation, result.Result.Outcome);
        Assert.Null(result.Result.Result);
        Assert.NotNull(result.Result.Usage);
    }

    [Fact]
    public async Task ConfigurationChangeDuringStartBlocksProvider()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Store.AfterStart = () => f.Options.CurrentValue.Enabled = false;
        var result = await f.Service.ExecuteAsync(7, approval);
        Assert.Equal(17L, result.RunId);
        Assert.Equal(AiOrchestrationOutcome.Disabled, result.Result.Outcome);
        Assert.Equal(0, f.Factory.Calls);
        Assert.Equal(1, f.Store.Completes);
    }

    [Fact]
    public async Task StartFailureNeverInvokesProviderAndReleasesGate()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Store.FailStart = true;
        await Assert.ThrowsAsync<AiPersistenceException>(() => f.Service.ExecuteAsync(7, approval));
        Assert.Equal(0, f.Factory.Calls);
        Assert.True(f.Gate.TryEnter(7));
        f.Gate.Exit(7);
    }

    [Fact]
    public async Task CompletionFailureNeverReturnsSuccessOrRetries()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Store.FailComplete = true;
        var failure = await Assert.ThrowsAsync<AiPersistenceException>(() => f.Service.ExecuteAsync(7, approval));
        Assert.Equal(17L, failure.RunId);
        Assert.Equal(1, f.Factory.Calls);
        Assert.Equal(1, f.Store.Completes);
        Assert.Equal(0, f.Store.Cancels);
        Assert.True(f.Gate.TryEnter(7));
        f.Gate.Exit(7);
    }

    [Fact]
    public async Task ProviderFailureIsCompletedWithSanitizedUsage()
    {
        var f = new Fixture();
        f.Factory.Respond = (_, _) => throw new AiExtractionException(AiFailureKind.Timeout,
            usage: new(new(-1, 2, null, 1), 0.1m, 0.01m));
        var result = await f.Service.ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiOrchestrationOutcome.Failed, result.Result.Outcome);
        Assert.Equal(AiFailureKind.ContractViolation, result.Result.Failure);
        Assert.NotNull(result.Result.Usage);
        Assert.Equal(0.1m, result.Result.Usage!.EstimatedMaximumUsd);
        Assert.Null(result.Result.Usage.Usage);
        Assert.Null(result.Result.Usage.ReportedCostUsd);
        Assert.Null(result.Result.Result);
        Assert.Equal(1, f.Store.Completes);
    }

    [Fact]
    public async Task ValidExceptionUsageIsRetained()
    {
        var f = new Fixture();
        var diagnostics = new AiUsageDiagnostics(new(1, 2, null, 3), 0.1m, 0.01m);
        f.Factory.Respond = (_, _) => throw new AiExtractionException(AiFailureKind.Timeout, usage: diagnostics);
        var result = await f.Service.ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiFailureKind.Timeout, result.Result.Failure);
        Assert.Equal(diagnostics, result.Result.Usage);
        Assert.Equal(1, f.Store.Completes);
    }

    [Fact]
    public async Task CancellationAfterProviderReturnsPreservesUsageWithoutProposal()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        using var cts = new CancellationTokenSource();
        f.Factory.Respond = (_, _) =>
        {
            cts.Cancel();
            return Task.FromResult(Proposal());
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service.ExecuteAsync(7, approval, cts.Token));
        Assert.Equal(1, f.Store.Cancels);
        Assert.Equal(120, f.Store.CancelledUsage!.Usage!.TotalTokens);
        Assert.Equal(0, f.Store.Completes);
        Assert.True(f.Gate.TryEnter(7));
        f.Gate.Exit(7);
    }

    [Fact]
    public async Task CancellationCleanupFailureIsExplicit()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        using var cts = new CancellationTokenSource();
        f.Store.FailCancel = true;
        f.Factory.Respond = (_, token) => { cts.Cancel(); token.ThrowIfCancellationRequested(); return Task.FromResult(Proposal()); };
        var failure = await Assert.ThrowsAsync<AiPersistenceException>(() => f.Service.ExecuteAsync(7, approval, cts.Token));
        Assert.Equal(17L, failure.RunId);
        Assert.Equal(1, f.Store.Cancels);
        Assert.Equal(0, f.Store.Completes);
    }

    [Fact]
    public async Task GateHeldDuringFinalTransactionAlsoBlocksDocumentDeletion()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Store.BeforeComplete = async () => { entered.TrySetResult(); await release.Task; };
        var run = f.Service.ExecuteAsync(7, approval);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var concurrent = await f.Service.ExecuteAsync(7, approval);
            Assert.Equal(AiOrchestrationOutcome.AlreadyInProgress, concurrent.Result.Outcome);
            Assert.Equal(1, f.Factory.Calls);
            // Dependencies must never be touched while gate is held.
            var documents = new PolicyDocumentService(null!, null!, null!, null!, null!, f.Gate);
            await Assert.ThrowsAsync<InvalidOperationException>(() => documents.DeleteAsync(7));
        }
        finally { release.TrySetResult(); }
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await run).Result.Outcome);
    }

    [Fact]
    public async Task DisabledProductionRegistrationDoesNotConnectToDatabase()
    {
        var services = new ServiceCollection();
        services.AddDbContextFactory<InsuranceAnalyzerDbContext>(options =>
            options.UseSqlServer("Server=localhost;Database=Unopened;Integrated Security=true;TrustServerCertificate=true"));
        services.AddPolicyAiExtraction(new ConfigurationBuilder().Build());
        services.AddSingleton<IAiInputPreparationService>(new Reader());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IAiPersistedExtractionService>();
        Assert.IsType<AiInterruptedRunRecoveryService>(scope.ServiceProvider.GetRequiredService<IAiInterruptedRunRecoveryService>());
        var result = await execution.ExecuteAsync(7);
        Assert.Equal(AiOrchestrationOutcome.Disabled, result.Result.Outcome);
        Assert.Null(result.RunId);
    }

    [Fact]
    public async Task CallerCancellationDuringCommitDoesNotTurnCommittedRunIntoCancelled()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        using var cts = new CancellationTokenSource();
        f.Store.BeforeComplete = () => { cts.Cancel(); return Task.CompletedTask; };
        var persisted = await f.Service.ExecuteAsync(7, approval, cts.Token);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, persisted.Result.Outcome);
        Assert.Equal(1, f.Store.Completes);
        Assert.Equal(0, f.Store.Cancels);
    }

    [Theory]
    [InlineData(AiPersistedRefusalReason.DocumentBusy, AiOrchestrationOutcome.AlreadyInProgress)]
    [InlineData(AiPersistedRefusalReason.DuplicateAttempt, AiOrchestrationOutcome.Failed)]
    [InlineData(AiPersistedRefusalReason.ApprovalAlreadyConsumed, AiOrchestrationOutcome.AuthorizationRequired)]
    public async Task DurableAdmissionRefusalNeverInvokesProvider(AiPersistedRefusalReason reason,
        AiOrchestrationOutcome outcome)
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Store.Refusal = reason;
        var result = await f.Service.ExecuteAsync(7, approval);
        Assert.Null(result.RunId);
        Assert.Equal(reason, result.RefusalReason);
        Assert.Equal(outcome, result.Result.Outcome);
        Assert.Equal(0, f.Factory.Calls);
        Assert.Equal(0, f.Store.Completes);
        Assert.True(f.Gate.TryEnter(7));
        f.Gate.Exit(7);
    }

    [Fact]
    public async Task EmptyApprovalIdentityRefusedBeforeDatabaseStart()
    {
        var f = new Fixture();
        var result = await f.Service.ExecuteAsync(7, await f.Approve(approvalId: Guid.Empty));
        Assert.Equal(AiOrchestrationOutcome.AuthorizationRequired, result.Result.Outcome);
        Assert.Null(result.RunId);
        Assert.Equal(0, f.Store.Starts);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task ExplicitReextractionIntentIsPassedToAdmission()
    {
        var f = new Fixture();
        var approval = await f.Approve(reextract: true);
        var result = await f.Service.ExecuteAsync(7, approval);
        Assert.Equal(AiOrchestrationOutcome.Succeeded, result.Result.Outcome);
        Assert.Equal(approval.ApprovalId, f.Store.Start!.Authorization!.ApprovalId);
        Assert.True(f.Store.Start.Authorization.AllowReextraction);
    }

    [Fact]
    public async Task LegacyOrchestratorRemainsNonPersisting()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        var result = await f.Orchestrator.ExecuteAsync(7, new AiExtractionAuthorization(approval.Fingerprint));
        Assert.Equal(AiOrchestrationOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, f.Store.Starts);
    }

    [Fact]
    public async Task MappingCreatesProposalEvidenceAndQualityFlags()
    {
        var f = new Fixture();
        var proposal = Proposal() with { Status = AiExtractionStatus.NeedsReview };
        var response = new AiOrchestrationResult(AiOrchestrationOutcome.RequiresReview,
            AiInputEligibility.Ready, proposal, proposal.Usage,
            QualityReviewFlags: [new(AiQualityReviewCode.LiteralValueNotSupported, "InsurerName", [1])]);
        var handle = new AiRunHandle(17, 7, "OpenAI", Digest, [1]);
        var aggregate = AiRunMapping.Proposal(handle, response, f.Reader.Current.Request!);
        Assert.NotNull(aggregate.Proposal);
        Assert.Equal("NeedsReview", aggregate.Proposal!.ExtractionStatus);
        Assert.True(aggregate.Proposal.QualityReviewPerformed);
        Assert.Equal(17L, aggregate.Proposal.RunId);
        Assert.Null(AiProposalJson.Decode(1, aggregate.Proposal.ProposalJson).Usage);
        Assert.Equal("InsurerName", Assert.Single(aggregate.Evidence).FieldPath);
        Assert.Equal("[1]", Assert.Single(aggregate.Flags).PageNumbersJson);
        var approval = await f.Approve();
        var row = AiRunMapping.Authorization(17, approval);
        Assert.Equal(64, row.ApprovedFingerprintHash.Length);
        Assert.NotEqual(approval.Fingerprint, row.ApprovedFingerprintHash);
        Assert.Equal(OpenAiPayloadPreparation.Hash(approval.Fingerprint), row.ApprovedFingerprintHash);
    }

    [Fact]
    public void MappingRejectsWrongDocumentAndInvalidFlagPage()
    {
        var f = new Fixture();
        var handle = new AiRunHandle(17, 7, "OpenAI", Digest, [1]);
        var response = new AiOrchestrationResult(AiOrchestrationOutcome.Succeeded,
            AiInputEligibility.Ready, Proposal() with { DocumentId = 9 }, QualityReviewFlags: []);
        Assert.Throws<AiExtractionException>(() => AiRunMapping.Proposal(handle, response, f.Reader.Current.Request!));
        response = response with
        {
            Outcome = AiOrchestrationOutcome.RequiresReview,
            Result = Proposal() with { Status = AiExtractionStatus.NeedsReview },
            QualityReviewFlags = [new(AiQualityReviewCode.LiteralValueNotSupported, "InsurerName", [9])]
        };
        Assert.Throws<AiExtractionException>(() => AiRunMapping.Proposal(handle, response, f.Reader.Current.Request!));
    }

    [Fact]
    public void UsageMappingKeepsOriginalEstimateAndRejectsOversizedCosts()
    {
        var row = new InsuranceAnalyzer.Core.Entities.Ai.AiUsageDiagnostic { EstimatedMaximumUsd = 0.05m };
        AiRunMapping.ApplyUsage(row, new(new(10, 2, null, 12), 0.01m, 0.001m));
        Assert.Equal(0.05m, row.EstimatedMaximumUsd);
        Assert.Equal(12, row.TotalTokens);
        AiRunMapping.ApplyUsage(row, new(new(10, 2, null, 12), 0.01m, decimal.MaxValue));
        Assert.Null(row.TotalTokens);
        Assert.Null(row.ReportedCostUsd);
        Assert.Equal(0.05m, row.EstimatedMaximumUsd);
        Assert.Null(AiUsageValidation.Sanitize(new(null, decimal.MaxValue, null)));
    }
}
