using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public interface IOpenAiPolicyTransport
{
    Task<OpenAiTransportResult> CompleteAsync(string instructions, string pageData, string schema,
        CancellationToken cancellationToken);
}

public sealed record OpenAiTransportResult(string Json, AiTokenUsage? Usage = null,
    AiFailureKind? Failure = null);
