using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
                (o.OpenAI is not null && o.OpenAI.HasValidCostControls()),
                "OpenAI requires model pricing and a request budget.")
            .ValidateOnStart();

        services.AddScoped<IAiInputPreparationService, AiInputPreparationService>();

        services.AddSingleton<AiExecutionGate>();
        services.AddSingleton<IAiExecutionProviderFactory, AiExecutionProviderFactory>();
        services.AddScoped<AiExtractionOrchestrator>();
        services.AddScoped<IAiExtractionOrchestrator>(sp => sp.GetRequiredService<AiExtractionOrchestrator>());
        services.AddScoped<IAiRunStore>(sp => new AiRunStore(
            sp.GetRequiredService<IDbContextFactory<InsuranceAnalyzerDbContext>>()));
        services.AddScoped<IAiPersistedExtractionService>(sp => new AiPersistedExtractionService(
            sp.GetRequiredService<AiExtractionOrchestrator>(), sp.GetRequiredService<IAiRunStore>()));
        services.AddScoped<IAiInterruptedRunRecoveryService>(sp => new AiInterruptedRunRecoveryService(
            sp.GetRequiredService<IDbContextFactory<InsuranceAnalyzerDbContext>>(), sp.GetRequiredService<AiExecutionGate>()));
        // Retain the low-level provider contract for existing callers/tests;
        // the orchestrator uses the factory with its own captured configuration.
        services.AddScoped<IAiPolicyExtractionProvider>(sp =>
            sp.GetRequiredService<IAiExecutionProviderFactory>().Create(
                AiExecutionProviderFactory.Capture(sp.GetRequiredService<IOptions<AiExtractionOptions>>().Value)));
        return services;
    }
}
