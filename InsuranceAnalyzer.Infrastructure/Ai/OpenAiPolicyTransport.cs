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
            StoredOutputEnabled = OpenAiPayloadPreparation.StoredOutput,
            MaxOutputTokenCount = maxOutputTokens,
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                OpenAiPayloadPreparation.SchemaName, BinaryData.FromString(schema),
                jsonSchemaIsStrict: OpenAiPayloadPreparation.StrictSchema)
        };
        ChatCompletion completion = await client.CompleteChatAsync(messages, options, cancellationToken);
        var usage = completion.Usage;
        var tokens = usage is null ? null : new AiTokenUsage(usage.InputTokenCount,
            usage.OutputTokenCount, usage.InputTokenDetails?.CachedTokenCount, usage.TotalTokenCount);
        if (!string.IsNullOrWhiteSpace(completion.Refusal) || completion.FinishReason == ChatFinishReason.ContentFilter)
            return new("", tokens, AiFailureKind.Refused);
        if (completion.FinishReason == ChatFinishReason.Length)
            return new("", tokens, AiFailureKind.Truncated);
        if (completion.FinishReason != ChatFinishReason.Stop ||
            completion.Content.Count != 1 ||
            string.IsNullOrWhiteSpace(completion.Content[0].Text))
            return new("", tokens, AiFailureKind.InvalidResponse);
        return new(completion.Content[0].Text, tokens);
    }
}
