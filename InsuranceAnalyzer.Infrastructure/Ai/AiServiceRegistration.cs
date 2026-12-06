using InsuranceAnalyzer.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenAI;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public static class AiServiceRegistration
{
    public static IServiceCollection AddPolicyAiExtraction(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiExtractionOptions>()
            .Bind(configuration.GetSection(AiExtractionOptions.SectionName))
            .Validate(o => !o.Enabled || o.Provider is "Mock" or "OpenAI",
                "Enabled AI extraction requires a supported provider.")
            .Validate(o => !o.Enabled || o.Provider != "OpenAI" ||
                (o.OpenAI is not null && !string.IsNullOrWhiteSpace(o.OpenAI.ApiKey) &&
                 !string.IsNullOrWhiteSpace(o.OpenAI.Model)),
                "Enabled OpenAI extraction requires an API key and model.")
            .Validate(o => !o.Enabled || o.Provider != "OpenAI" ||
                (o.OpenAI is not null && o.OpenAI.HasValidLimits()),
                "OpenAI extraction limits are out of range.")
             .Validate(o => !o.Enabled || o.Provider != "OpenAI" ||
                (o.OpenAI is not null && o.OpenAI.AllowExternalAi && o.OpenAI.HasValidCostControls()),
                "OpenAI requires external authorization, model pricing and a request budget.")
            .ValidateOnStart();

        services.AddScoped<IAiInputPreparationService, AiInputPreparationService>();

        services.AddSingleton<IOpenAiPolicyTransport>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiExtractionOptions>>().Value;
            if (!options.Enabled || options.Provider != "OpenAI")
                throw new InvalidOperationException("OpenAI transport is not enabled.");
            var client = new OpenAIClient(new ApiKeyCredential(options.OpenAI.ApiKey!),
                new OpenAIClientOptions
                {
                    RetryPolicy = new ClientRetryPolicy(options.OpenAI.MaxRetries),
                    NetworkTimeout = TimeSpan.FromSeconds(options.OpenAI.TimeoutSeconds)
                });
            return new OpenAiPolicyTransport(client.GetChatClient(options.OpenAI.Model!),
                options.OpenAI.MaxOutputTokens);
        });

        services.AddScoped<IAiPolicyExtractionProvider>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiExtractionOptions>>().Value;
            if (!options.Enabled) return new DisabledAiPolicyExtractionProvider();
            return options.Provider switch
            {
                "Mock" => new MockAiPolicyExtractionProvider(),
                "OpenAI" => new OpenAiPolicyExtractionProvider(
                    sp.GetRequiredService<IOpenAiPolicyTransport>(), options.OpenAI),
                _ => throw new InvalidOperationException("Unsupported AI provider.")
            };
        });
        return services;
    }
}
