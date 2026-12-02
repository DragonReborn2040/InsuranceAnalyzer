namespace InsuranceAnalyzer.Application.Ai;

public interface IAiPolicyExtractionProvider
{
    Task<AiPolicyExtractionResult> ExtractAsync(
        AiPolicyExtractionRequest request,
        CancellationToken cancellationToken = default);
}
