using InsuranceAnalyzer.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenAI;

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
            .ValidateOnStart();

        services.AddSingleton<IOpenAiPolicyTransport>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiExtractionOptions>>().Value;
            if (!options.Enabled || options.Provider != "OpenAI")
                throw new InvalidOperationException("OpenAI transport is not enabled.");
            return new OpenAiPolicyTransport(new OpenAIClient(options.OpenAI.ApiKey!)
                .GetChatClient(options.OpenAI.Model!));
        });

        services.AddScoped<IAiPolicyExtractionProvider>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiExtractionOptions>>().Value;
            if (!options.Enabled) return new DisabledAiPolicyExtractionProvider();
            return options.Provider switch
            {
                "Mock" => new MockAiPolicyExtractionProvider(),
                "OpenAI" => new OpenAiPolicyExtractionProvider(
                    sp.GetRequiredService<IOpenAiPolicyTransport>()),
                _ => throw new InvalidOperationException("Unsupported AI provider.")
            };
        });
        return services;
    }
}
