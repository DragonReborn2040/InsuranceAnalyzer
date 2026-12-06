using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class DisabledAiPolicyExtractionProvider : IAiPolicyExtractionProvider
{
    public Task<AiPolicyExtractionResult> ExtractAsync(
        AiPolicyExtractionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("AI extraction is disabled.");
    }
}
