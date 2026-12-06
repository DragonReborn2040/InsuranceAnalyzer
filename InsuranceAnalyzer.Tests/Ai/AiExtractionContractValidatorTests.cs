using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class AiExtractionContractValidatorTests
{
    private static AiPolicyExtractionRequest Request() => new(12,
        new[] { new AiExtractionPage(1, "page one", "Good", "PdfPig"),
                new AiExtractionPage(2, "page two", "NeedsReview", "PaddleOcr") });
    private static AiField<T> Missing<T>() => new(default, AiValueStatus.Missing);
    private static AiPolicyExtractionResult Result(AiField<string>? policyNumber = null) =>
        new(12, "TestProvider", AiExtractionStatus.NeedsReview,
            policyNumber ?? Missing<string>(), Missing<string>(), Missing<int?>(),
            Array.Empty<AiBenefit>(), Array.Empty<AiSurrenderValue>(),
            Array.Empty<AiPolicyClause>(), Array.Empty<AiExtractionIssue>());

    [Fact]
    public void ValidMissingAndUncertainFieldsAreAccepted() =>
        Assert.Empty(AiExtractionContractValidator.ValidateResult(Request(), Result()));

    [Fact]
    public void ConfidenceOutsideRangeIsRejected()
    {
        var result = Result(new AiField<string>("AB123", AiValueStatus.Extracted, 1.2m));
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), result),
            x => x.Contains("confidence"));
    }

    [Fact]
    public void SourceMustReferToActualDocumentPage()
    {
        var field = new AiField<string>("AB123", AiValueStatus.Extracted, 0.8m,
            new[] { new AiSourceReference(8, "AB123") });
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), Result(field)),
            x => x.Contains("source page"));
    }

    [Fact]
    public void ConflictingFieldNeedsCompetingValues()
    {
        var field = new AiField<string>(null, AiValueStatus.Conflicting, null,
            Alternatives: new[] { new AiAlternative<string>("A", new[] { new AiSourceReference(1, "page one") }) });
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), Result(field)),
            x => x.Contains("at least two alternatives"));
    }

    [Fact]
    public void ConflictWithTwoAlternativesCanBeRepresented()
    {
        var field = new AiField<string>(null, AiValueStatus.Conflicting, null,
            new[] { new AiSourceReference(1), new AiSourceReference(2) },
            new[] { new AiAlternative<string>("ABC", new[] { new AiSourceReference(1, "page one") }), new AiAlternative<string>("XYZ", new[] { new AiSourceReference(2, "page two") }) });
        Assert.Empty(AiExtractionContractValidator.ValidateResult(Request(), Result(field)));
    }

    [Fact]
    public void GuaranteedAndNonGuaranteedBenefitsRemainDistinct()
    {
        var guaranteed = new AiBenefit(new AiField<AiBenefitType?>(AiBenefitType.Maturity, AiValueStatus.Extracted), new AiField<AiGuaranteeType?>(AiGuaranteeType.Guaranteed, AiValueStatus.Extracted),
            new AiField<decimal?>(100000m, AiValueStatus.Extracted), Missing<int?>(), Missing<string>());
        var nonguaranteed = guaranteed with { Guarantee = new AiField<AiGuaranteeType?>(AiGuaranteeType.NonGuaranteed, AiValueStatus.Extracted) };
        Assert.NotEqual(guaranteed.Guarantee, nonguaranteed.Guarantee);
    }

    [Fact]
    public void DuplicatePageNumbersAreRejected()
    {
        var request = new AiPolicyExtractionRequest(1,
            new[] { new AiExtractionPage(1, "first", "Good", "PdfPig"),
                    new AiExtractionPage(1, "second", "Good", "PdfPig") });
        Assert.Throws<ArgumentException>(() =>
            AiExtractionContractValidator.ValidateRequest(request));
    }

    [Fact]
    public void MissingFieldsCannotContainValues()
    {
        var field = new AiField<string>("ABC", AiValueStatus.Missing);
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), Result(field)),
            x => x.Contains("missing fields"));
    }
    [Fact]
    public void ExtractedFieldRequiresEvidence()
    {
        var field = new AiField<string>("ABC", AiValueStatus.Extracted);
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), Result(field)),
            x => x.Contains("require source evidence"));
    }

    [Fact]
    public void FabricatedExcerptIsRejected()
    {
        var field = new AiField<string>("ABC", AiValueStatus.Extracted,
            Sources: new[] { new AiSourceReference(1, "ABC") });
        Assert.Contains(AiExtractionContractValidator.ValidateResult(Request(), Result(field)),
            x => x.Contains("does not occur"));
    }

    [Fact]
    public void WhitespaceNormalizedExcerptIsAccepted()
    {
        var field = new AiField<string>("one", AiValueStatus.Extracted,
            Sources: new[] { new AiSourceReference(1, "page  one") });
        Assert.Empty(AiExtractionContractValidator.ValidateResult(Request(), Result(field)));
    }
}
