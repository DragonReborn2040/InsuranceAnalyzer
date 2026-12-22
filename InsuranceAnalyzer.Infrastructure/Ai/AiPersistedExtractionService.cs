using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Internal implementation, exposed only as an opt-in Application contract.
// No UI endpoint, scheduled background job, or upload workflow calls this.
internal sealed class AiPersistedExtractionService(AiExtractionOrchestrator orchestrator, IAiRunStore store)
    : IAiPersistedExtractionService
{
    public Task<AiOrchestrationPreparation> PrepareAsync(int documentId, CancellationToken cancellationToken = default)
        => orchestrator.PrepareAsync(documentId, cancellationToken);

    public Task<AiPersistedExtractionResult> ExecuteAsync(int documentId,
        AiPersistedAuthorization? authorization = null, CancellationToken cancellationToken = default)
        => orchestrator.ExecutePersistedAsync(documentId, authorization, store, cancellationToken);
}
