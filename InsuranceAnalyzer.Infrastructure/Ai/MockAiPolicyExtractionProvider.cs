using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// A safe contract stub: it NEVER fabricates financial findings or claims to have analyzed text.
public sealed class MockAiPolicyExtractionProvider : IAiPolicyExtractionProvider
{
    public Task<AiPolicyExtractionResult> ExtractAsync(
        AiPolicyExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AiExtractionContractValidator.ValidateRequest(request);
        static AiField<T> Missing<T>() => new(default, AiValueStatus.Missing);
        var result = new AiPolicyExtractionResult(
            request.DocumentId,
            "Mock",
            AiExtractionStatus.NoFindings,
            Missing<string>(),
            Missing<string>(),
            Missing<int?>(),
            Array.Empty<AiBenefit>(),
            Array.Empty<AiSurrenderValue>(),
            Array.Empty<AiPolicyClause>(),
            new[] {
                new AiExtractionIssue(
                    "MOCK_ONLY",
                    "Mock provider does not inspect or extract policy information.",
                    AiIssueSeverity.Information)
            });
        return Task.FromResult(result);
    }
}
