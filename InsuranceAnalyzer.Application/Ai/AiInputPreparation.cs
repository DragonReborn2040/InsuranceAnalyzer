namespace InsuranceAnalyzer.Application.Ai;

public enum AiInputEligibility
{
    Ready, ReadyWithReview, DocumentNotFound, ProcessingIncomplete,
    InvalidPageRecords, NoUsableText, PrivacyPreparationFailed
}

// The request contains only the prepared page snapshot, never the policyholder
// metadata. Preparation does not grant consent or invoke any provider.
public sealed record AiInputPreparationResult(
    AiInputEligibility Eligibility,
    AiPolicyExtractionRequest? Request = null,
    int UsablePages = 0,
    int MissingPages = 0,
    int RedactedPages = 0);

public interface IAiInputPreparationService
{
    Task<AiInputPreparationResult> PrepareAsync(int documentId,
        CancellationToken cancellationToken = default);
}
