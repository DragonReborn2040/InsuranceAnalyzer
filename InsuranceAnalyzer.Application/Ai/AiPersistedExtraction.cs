namespace InsuranceAnalyzer.Application.Ai;

// Supplied by a trusted local caller after a genuine positive preview decision.
// Not an authentication token. Never log this object or the full fingerprint.
public sealed class AiPersistedAuthorization
{
    // Generated once by the trusted approval workflow for this positive decision;
    // retries must reuse the same identity. Never mint a new ID on execution.
    public required Guid ApprovalId { get; init; }
    public bool AllowReextraction { get; init; }
    public required string Fingerprint { get; init; }
    public required string AuthorizedBy { get; init; }
    public required string ConsentVersion { get; init; }
    public required DateTime AuthorizedUtc { get; init; }
    public required DateTime ExpiresUtc { get; init; }
}

// Null RunId means preflight refused execution; no database run was created.
public enum AiPersistedRefusalReason { DocumentBusy, DuplicateAttempt, ApprovalAlreadyConsumed, SourceChanged }

public sealed record AiPersistedExtractionResult(long? RunId, AiOrchestrationResult Result,
    AiPersistedRefusalReason? RefusalReason = null);

// A persistence error is distinct from a provider failure. A known run ID
// does not imply a successful commit. Do not automatically retry the provider.
public sealed class AiPersistenceException(long? runId)
    : InvalidOperationException("AI extraction persistence could not be confirmed.")
{
    public long? RunId { get; } = runId;
}

public interface IAiPersistedExtractionService
{
    Task<AiOrchestrationPreparation> PrepareAsync(int documentId,
        CancellationToken cancellationToken = default);
    Task<AiPersistedExtractionResult> ExecuteAsync(int documentId,
        AiPersistedAuthorization? authorization = null,
        CancellationToken cancellationToken = default);
}

// Explicit maintenance only, not an automatic lease takeover. The caller must
// verify that all workers for this document have stopped and no call is active.
public sealed class AiInterruptedRunRecoveryRequest
{
    public required int DocumentId { get; init; }
    public required long RunId { get; init; }
    public required byte[] ExpectedRowVersion { get; init; }
    public required bool ConfirmedNoActiveWorker { get; init; }
}

public enum AiRecoveryOutcome { Recovered, Busy, InvalidRequest, NotRecoverable }

public interface IAiInterruptedRunRecoveryService
{
    Task<AiRecoveryOutcome> RecoverAsync(AiInterruptedRunRecoveryRequest request,
        CancellationToken cancellationToken = default);
}
