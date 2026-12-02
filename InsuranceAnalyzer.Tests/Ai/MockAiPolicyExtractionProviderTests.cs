using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class MockAiPolicyExtractionProviderTests
{
    private static AiPolicyExtractionRequest Request() => new(7,
        new[] { new AiExtractionPage(1, "Guaranteed surrender value 1000", "Good", "PdfPig") });

    [Fact]
    public async Task MockReturnsValidSafeNoFindingsContract()
    {
        var request = Request();
        var result = await new MockAiPolicyExtractionProvider().ExtractAsync(request);
        Assert.Equal(7, result.DocumentId);
        Assert.Equal("Mock", result.Provider);
        Assert.Equal(AiExtractionStatus.NoFindings, result.Status);
        Assert.Empty(result.Benefits);
        Assert.Empty(result.SurrenderValues);
        Assert.Contains(result.Issues, x => x.Code == "MOCK_ONLY");
        Assert.Empty(AiExtractionContractValidator.ValidateResult(request, result));
    }

    [Fact]
    public async Task MockDoesNotTreatInputAsRealFinancialData()
    {
        var result = await new MockAiPolicyExtractionProvider().ExtractAsync(Request());
        Assert.Equal(AiValueStatus.Missing, result.PolicyNumber.Status);
        Assert.Null(result.PolicyNumber.Value);
    }

    [Fact]
    public async Task CancellationIsHonored()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new MockAiPolicyExtractionProvider().ExtractAsync(Request(), cts.Token));
    }

    [Fact]
    public async Task InvalidRequestIsRejected()
    {
        var request = new AiPolicyExtractionRequest(0, Request().Pages);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new MockAiPolicyExtractionProvider().ExtractAsync(request));
    }
}
