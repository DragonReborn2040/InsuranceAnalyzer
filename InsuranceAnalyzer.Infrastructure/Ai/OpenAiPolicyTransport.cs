using OpenAI.Chat;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class OpenAiPolicyTransport(ChatClient client, int maxOutputTokens = 16_000) : IOpenAiPolicyTransport
{
    public async Task<OpenAiTransportResult> CompleteAsync(string instructions, string pageData,
        string schema, CancellationToken cancellationToken)
    {
        ChatMessage[] messages = [new SystemChatMessage(instructions), new UserChatMessage(pageData)];
        var options = new ChatCompletionOptions
        {
            StoredOutputEnabled = false,
            MaxOutputTokenCount = maxOutputTokens,
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                PolicyExtractionPrompt.Version, BinaryData.FromString(schema), jsonSchemaIsStrict: true)
        };
        ChatCompletion completion = await client.CompleteChatAsync(messages, options, cancellationToken);
        if (!string.IsNullOrWhiteSpace(completion.Refusal) || completion.FinishReason == ChatFinishReason.ContentFilter)
            throw new AiExtractionException(AiFailureKind.Refused);
        if (completion.FinishReason == ChatFinishReason.Length)
            throw new AiExtractionException(AiFailureKind.Truncated);
        if (completion.FinishReason != ChatFinishReason.Stop ||
            completion.Content.Count != 1 ||
            string.IsNullOrWhiteSpace(completion.Content[0].Text))
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        var usage = completion.Usage;
        return new OpenAiTransportResult(completion.Content[0].Text, usage is null ? null :
            new AiTokenUsage(usage.InputTokenCount, usage.OutputTokenCount,
                usage.InputTokenDetails?.CachedTokenCount, usage.TotalTokenCount));
    }
}
