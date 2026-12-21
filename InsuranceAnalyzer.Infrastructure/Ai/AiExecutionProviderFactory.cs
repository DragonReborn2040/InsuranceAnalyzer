using InsuranceAnalyzer.Application.Ai;
using OpenAI;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public interface IAiExecutionProviderFactory
{
    IAiPolicyExtractionProvider Create(AiExtractionOptions settings);
}

public sealed class AiExecutionProviderFactory : IAiExecutionProviderFactory
{
    public IAiPolicyExtractionProvider Create(AiExtractionOptions settings)
    {
        if (!settings.Enabled) return new DisabledAiPolicyExtractionProvider();
        if (settings.Provider == "Mock") return new MockAiPolicyExtractionProvider();
        if (settings.Provider != "OpenAI") throw new InvalidOperationException("Unsupported AI provider.");
        var options = settings.OpenAI;
        if (!options.AllowExternalAi) return new DisabledAiPolicyExtractionProvider();
        // Client and provider share one captured configuration; no singleton client
        // can retain a stale model or output-token limit after a config reload.
        var client = new OpenAIClient(new ApiKeyCredential(options.ApiKey!),
            new OpenAIClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(options.MaxRetries),
                NetworkTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds)
            });
        return new OpenAiPolicyExtractionProvider(
            new OpenAiPolicyTransport(client.GetChatClient(options.Model!), options.MaxOutputTokens), options);
    }

    internal static AiExtractionOptions Capture(AiExtractionOptions source) => new()
    {
        Enabled = source.Enabled, Provider = source.Provider,
        OpenAI = new()
        {
            ApiKey = source.OpenAI?.ApiKey, Model = source.OpenAI?.Model,
            AllowExternalAi = source.OpenAI?.AllowExternalAi ?? false,
            MaxRetries = source.OpenAI?.MaxRetries ?? 2,
            TimeoutSeconds = source.OpenAI?.TimeoutSeconds ?? 120,
            MaxPages = source.OpenAI?.MaxPages ?? 100,
            MaxPageDataBytes = source.OpenAI?.MaxPageDataBytes ?? 512_000,
            MaxResponseBytes = source.OpenAI?.MaxResponseBytes ?? 1_000_000,
            MaxOutputTokens = source.OpenAI?.MaxOutputTokens ?? 16_000,
            MaxRequestCostUsd = source.OpenAI?.MaxRequestCostUsd,
            Pricing = new()
            {
                InputUsdPerMillion = source.OpenAI?.Pricing?.InputUsdPerMillion,
                CachedInputUsdPerMillion = source.OpenAI?.Pricing?.CachedInputUsdPerMillion,
                OutputUsdPerMillion = source.OpenAI?.Pricing?.OutputUsdPerMillion
            }
        }
    };
}
