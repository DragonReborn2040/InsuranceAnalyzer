namespace InsuranceAnalyzer.Application.Ai;

public enum AiOrchestrationOutcome
{
    Ready, Succeeded, RequiresReview, NoFindings, MockCompleted, Disabled,
    NotEligible, AuthorizationRequired, StalePreparation, AlreadyInProgress, Failed
}

// A positive decision by the caller, not a value automatically derived during execution.
// No UI or external consent workflow is introduced in this phase.
public sealed record AiExtractionAuthorization(string Fingerprint);

// Preview contains potentially sensitive masked text. Do not log, persist or expose
// it without local human review. A normal class avoids record-generated ToString().
public sealed class AiOutboundPreview
{
    public required string Fingerprint { get; init; }
    public required string Model { get; init; }
    public required string Instructions { get; init; }
    public required string PageData { get; init; }
    public required string Schema { get; init; }
    public required string SchemaName { get; init; }
    public required int MaxOutputTokens { get; init; }
    public required decimal EstimatedMaximumUsd { get; init; }
}

public sealed record AiOrchestrationPreparation(
    AiOrchestrationOutcome Outcome, AiInputEligibility? Eligibility = null,
    AiOutboundPreview? Preview = null, AiFailureKind? Failure = null);

public sealed record AiOrchestrationResult(
    AiOrchestrationOutcome Outcome, AiInputEligibility? Eligibility = null,
    AiPolicyExtractionResult? Result = null, AiUsageDiagnostics? Usage = null,
    AiFailureKind? Failure = null,
    IReadOnlyList<AiQualityReviewFlag>? QualityReviewFlags = null);

public interface IAiExtractionOrchestrator
{
    Task<AiOrchestrationPreparation> PrepareAsync(int documentId,
        CancellationToken cancellationToken = default);
    Task<AiOrchestrationResult> ExecuteAsync(int documentId,
        AiExtractionAuthorization? authorization = null,
        CancellationToken cancellationToken = default);
}
