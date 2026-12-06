using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class AiServiceRegistrationTests
{
    private static ServiceProvider Services(bool enabled, string provider, string? key = null, string? model = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AiExtraction:Enabled"] = enabled.ToString(),
                ["AiExtraction:Provider"] = provider,
                ["AiExtraction:OpenAI:ApiKey"] = key,
                ["AiExtraction:OpenAI:Model"] = model
            }).Build();
        return new ServiceCollection().AddPolicyAiExtraction(config).BuildServiceProvider();
    }

    [Fact]
    public void DisabledDoesNotRequireCredentials()
    {
        using var services = Services(false, "OpenAI");
        using var scope = services.CreateScope();
        Assert.IsType<DisabledAiPolicyExtractionProvider>(scope.ServiceProvider.GetRequiredService<IAiPolicyExtractionProvider>());
    }

    [Fact]
    public void MockDoesNotRequireCredentials()
    {
        using var services = Services(true, "Mock");
        using var scope = services.CreateScope();
        Assert.IsType<MockAiPolicyExtractionProvider>(scope.ServiceProvider.GetRequiredService<IAiPolicyExtractionProvider>());
    }

    [Theory]
    [InlineData("Unknown", "test-key", "test-model")]
    [InlineData("OpenAI", null, "test-model")]
    [InlineData("OpenAI", "test-key", null)]
    public void InvalidEnabledConfigurationFails(string provider, string? key, string? model)
    {
        using var services = Services(true, provider, key, model);
        Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<AiExtractionOptions>>().Value);
    }

    [Fact]
    public async Task OpenAiProviderIsWiredButCannotTransmitPolicyDataYet()
    {
        using var services = Services(true, "OpenAI", "test-key", "test-model");
        using var scope = services.CreateScope();
        var provider = Assert.IsType<OpenAiPolicyExtractionProvider>(scope.ServiceProvider.GetRequiredService<IAiPolicyExtractionProvider>());
        await Assert.ThrowsAsync<NotSupportedException>(async () => await provider.ExtractAsync(
            new AiPolicyExtractionRequest(1, new[] { new AiExtractionPage(1, "text", "Good", "PdfPig") })));
    }
}
