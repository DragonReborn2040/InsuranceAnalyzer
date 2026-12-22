namespace InsuranceAnalyzer.Application.Ai;

// Supplied by a trusted local caller after a genuine positive preview decision.
// Not an authentication token. Never log this object or the full fingerprint.
public sealed class AiPersistedAuthorization
{
    public required string Fingerprint { get; init; }
    public required string AuthorizedBy { get; init; }
    public required string ConsentVersion { get; init; }
    public required DateTime AuthorizedUtc { get; init; }
    public required DateTime ExpiresUtc { get; init; }
}

// Null RunId means preflight refused execution; no database run was created.
public sealed record AiPersistedExtractionResult(long? RunId, AiOrchestrationResult Result);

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
