using InsuranceAnalyzer.Application.Ai;
using OpenAI;
using OpenAI.Chat;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Phase 3B.1: SDK wiring only. No policy data is transmitted until 3B.2.
public sealed class OpenAiPolicyExtractionProvider : IAiPolicyExtractionProvider
{
    private readonly ChatClient _client;

    public OpenAiPolicyExtractionProvider(OpenAIClient client, string model)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        _client = client.GetChatClient(model);
    }

    public Task<AiPolicyExtractionResult> ExtractAsync(
        AiPolicyExtractionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AiExtractionContractValidator.ValidateRequest(request);
        throw new NotSupportedException("OpenAI extraction requires the Phase 3B.2 prompt and schema.");
    }
}
