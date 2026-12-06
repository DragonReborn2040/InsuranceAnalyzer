using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class OpenAiCostPrivacyTests
{
    private static AiPolicyExtractionRequest Request(bool authorized = true) =>
        new(1, [new(7, "Policy number: ABC123\nEmail: person@example.com\nPAN ABCDE1234F\nGuaranteed maturity 1000", "Good", "PdfPig")], authorized);

    private sealed class Capture : IOpenAiPolicyTransport
    {
        public int Calls { get; private set; }
        public string? Data { get; private set; }
        public Task<OpenAiTransportResult> CompleteAsync(string instructions, string pageData, string schema,
            CancellationToken cancellationToken)
        {
            Calls++;
            Data = pageData;
            return Task.FromResult(new OpenAiTransportResult("{}"));
        }
    }

    [Fact]
    public void CachedTokensAreNotDoubleCharged()
    {
        var pricing = TestAiOptions.Authorized().Pricing;
        Assert.Equal(2m, pricing.Calculate(new(1_000_000, 750_000, 1_000_000, 1_750_000)));
        Assert.Equal(2.5m, pricing.Calculate(new(1_000_000, 750_000, null, 1_750_000)));
        Assert.False(new AiTokenUsage(100, 20, 101, 120).IsValid);
        Assert.False(new AiTokenUsage(100, 20, 50, 170).IsValid);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BothAuthorizationsAreRequired(bool configured, bool requested)
    {
        var options = TestAiOptions.Authorized();
        options.AllowExternalAi = configured;
        var transport = new Capture();
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, options).ExtractAsync(Request(requested)));
        Assert.Equal(AiFailureKind.AuthorizationRequired, ex.Kind);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task BudgetRejectionPreventsNetworkCall()
    {
        var options = TestAiOptions.Authorized();
        options.MaxRequestCostUsd = 0.000001m;
        var transport = new Capture();
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, options).ExtractAsync(Request()));
        Assert.Equal(AiFailureKind.BudgetExceeded, ex.Kind);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task OnlyMaskedPagesReachTransport()
    {
        var transport = new Capture();
        await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, TestAiOptions.Authorized()).ExtractAsync(Request()));
        Assert.Equal(1, transport.Calls);
        Assert.DoesNotContain("ABC123", transport.Data!);
        Assert.DoesNotContain("person@example.com", transport.Data!);
        Assert.DoesNotContain("ABCDE1234F", transport.Data!);
        Assert.Contains("Guaranteed maturity 1000", transport.Data!);
        Assert.Contains("\"pageNumber\":7", transport.Data!);
        Assert.Contains("[REDACTED]", transport.Data!);
    }

    [Fact]
    public void MissingPricingFailsClosed()
    {
        Assert.False(new OpenAiOptions().HasValidCostControls());
        var options = TestAiOptions.Authorized();
        options.Pricing.CachedInputUsdPerMillion = 2;
        Assert.False(options.HasValidCostControls());
    }
}
