using OpenAI.Chat;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class OpenAiPolicyTransport(ChatClient client) : IOpenAiPolicyTransport
{
    public async Task<string> CompleteAsync(string instructions, string pageData,
        string schema, CancellationToken cancellationToken)
    {
        ChatMessage[] messages = [new SystemChatMessage(instructions), new UserChatMessage(pageData)];
        var options = new ChatCompletionOptions
        {
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                PolicyExtractionPrompt.Version, BinaryData.FromString(schema), jsonSchemaIsStrict: true)
        };
        ChatCompletion completion = await client.CompleteChatAsync(messages, options, cancellationToken);
        if (completion.FinishReason != ChatFinishReason.Stop ||
            !string.IsNullOrWhiteSpace(completion.Refusal) ||
            completion.Content.Count != 1 ||
            string.IsNullOrWhiteSpace(completion.Content[0].Text))
            throw new InvalidOperationException("OpenAI did not return a complete extraction.");
        return completion.Content[0].Text;
    }
}
