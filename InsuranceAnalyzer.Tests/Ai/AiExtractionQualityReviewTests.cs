using InsuranceAnalyzer.Application.Ai;
using static InsuranceAnalyzer.Tests.Ai.SyntheticPolicyFixtures;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class AiExtractionQualityReviewTests
{
    private static AiPolicyExtractionResult Result() => new(7, "OpenAI", AiExtractionStatus.Completed,
        Missing<string>(), Missing<string>(), Missing<int?>(), [], [], [], []);

    // Review tests are evaluated only after the contract gate accepts the excerpt.
    private static IReadOnlyList<AiQualityReviewFlag> Review(AiPolicyExtractionResult result, string text)
    {
        var request = new AiPolicyExtractionRequest(7, [new(1, text, "Good", "PdfPig")]);
        var normalized = AiExtractionContractValidator.ValidateAndNormalize(request, result);
        return AiExtractionQualityReview.Assess(normalized);
    }

    [Theory]
    [InlineData("Annual premium INR 1,00,000", 100000, false)]
    [InlineData("Annual premium INR 100,000", 100000, false)]
    [InlineData("Premium 100.50.", 100.5, false)]
    [InlineData("Premium 0", 0, false)]
    [InlineData("Premium 1000", 100, true)]
    [InlineData("Premium 100", 1000, true)]
    [InlineData("Premium factor 100%", 100, true)]
    [InlineData("Premium one lakh", 100000, true)]
    [InlineData("Premium -100", 100, true)]
    [InlineData("Year 5: INR 250000", 5, true)]
    [InlineData("GSV INR 100; SSV INR 200", 100, true)]
    [InlineData("Year 5: INR 250000", 250000, false)]
    public void MonetaryLiteralCheckIsConservative(string evidence, double amount, bool flagged)
    {
        var result = Result() with { PremiumAmount = Found<decimal?>((decimal)amount, 1, evidence) };
        var flags = Review(result, evidence);
        if (flagged)
        {
            var item = Assert.Single(flags);
            Assert.Equal(AiQualityReviewCode.LiteralValueNotSupported, item.Code);
            Assert.Equal("PremiumAmount", item.FieldPath);
            Assert.Equal(1, Assert.Single(item.PageNumbers));
            Assert.DoesNotContain(evidence, item.ToString());
        }
        else Assert.Empty(flags);
    }

    [Theory]
    [InlineData("30% of premiums", 30, false)]
    [InlineData("30 percent of premiums", 30, false)]
    [InlineData("30 per cent of premiums", 30, false)]
    [InlineData("30% of premiums", 0.3, true)]
    [InlineData("Amount 30", 30, true)]
    public void PercentageRequiresExplicitUnits(string evidence, double amount, bool flagged)
    {
        var s = new AiSurrenderValue(Missing<int?>(), Missing<decimal?>(),
            Missing<AiGuaranteeType?>(), Missing<string>(),
            SurrenderFactorPercent: Found<decimal?>((decimal)amount, 1, evidence));
        var flags = Review(Result() with { SurrenderValues = [s] }, evidence);
        if (flagged) Assert.Equal(AiQualityReviewCode.PercentageNotSupported, Assert.Single(flags).Code);
        else Assert.Empty(flags);
    }

    [Theory]
    [InlineData("guaranteed benefit", AiGuaranteeType.Guaranteed, false)]
    [InlineData("non-guaranteed benefit", AiGuaranteeType.Guaranteed, true)]
    [InlineData("not guaranteed", AiGuaranteeType.Guaranteed, true)]
    [InlineData("not a guaranteed benefit", AiGuaranteeType.Guaranteed, true)]
    [InlineData("non-guaranteed benefit", AiGuaranteeType.NonGuaranteed, false)]
    [InlineData("guaranteed and non-guaranteed amounts", AiGuaranteeType.Guaranteed, true)]
    [InlineData("benefit illustration", AiGuaranteeType.NonGuaranteed, true)]
    public void GuaranteeNeedsSupportingQualifier(string evidence, AiGuaranteeType guarantee, bool flagged)
    {
        var benefit = new AiBenefit(Missing<AiBenefitType?>(), Found<AiGuaranteeType?>(guarantee, 1, evidence),
            Missing<decimal?>(), Missing<int?>(), Missing<string>());
        var flags = Review(Result() with { Benefits = [benefit] }, evidence);
        if (flagged) Assert.Equal(AiQualityReviewCode.ClassificationNotSupported, Assert.Single(flags).Code);
        else Assert.Empty(flags);
    }

    [Theory]
    [InlineData("Guaranteed Surrender Value", AiSurrenderValueType.GuaranteedSurrenderValue, false)]
    [InlineData("SSV", AiSurrenderValueType.SpecialSurrenderValue, false)]
    [InlineData("Special Surrender Value", AiSurrenderValueType.GuaranteedSurrenderValue, true)]
    [InlineData("non-guaranteed surrender value", AiSurrenderValueType.GuaranteedSurrenderValue, true)]
    [InlineData("GSV and SSV", AiSurrenderValueType.SpecialSurrenderValue, true)]
    public void SurrenderValueTypesAreNotInterchangeable(string evidence, AiSurrenderValueType type, bool flagged)
    {
        var s = new AiSurrenderValue(Missing<int?>(), Missing<decimal?>(),
            Missing<AiGuaranteeType?>(), Missing<string>(), Type: Found<AiSurrenderValueType?>(type, 1, evidence));
        var flags = Review(Result() with { SurrenderValues = [s] }, evidence);
        if (flagged) Assert.Equal(AiQualityReviewCode.ClassificationNotSupported, Assert.Single(flags).Code);
        else Assert.Empty(flags);
    }

    [Theory]
    [InlineData("only after five premiums are paid", AiEligibilityType.Conditional, false)]
    [InlineData("without conditions", AiEligibilityType.Unconditional, false)]
    [InlineData("subject to premiums being paid", AiEligibilityType.Unconditional, true)]
    [InlineData("guaranteed benefit", AiEligibilityType.Conditional, true)]
    public void GuaranteeAndEligibilityAreIndependent(string evidence, AiEligibilityType eligibility, bool flagged)
    {
        var s = new AiSurrenderValue(Missing<int?>(), Missing<decimal?>(),
            Missing<AiGuaranteeType?>(), Found(evidence, 1, evidence),
            Eligibility: Found<AiEligibilityType?>(eligibility, 1, evidence));
        var flags = Review(Result() with { SurrenderValues = [s] }, evidence);
        if (flagged) Assert.Equal(AiQualityReviewCode.ClassificationNotSupported, Assert.Single(flags).Code);
        else Assert.Empty(flags);
    }

    [Theory]
    [InlineData("2025-02-01", false)]
    [InlineData("2025-01-02", true)]
    [InlineData("01/02/2025", true)]
    public void DatesWithoutDirectIsoEvidenceRequireReview(string evidence, bool flagged)
    {
        var flags = Review(Result() with
        {
            CommencementDate = Found<DateOnly?>(new DateOnly(2025, 2, 1), 1, evidence)
        }, evidence);
        if (flagged) Assert.Equal(AiQualityReviewCode.DateNotClearlySupported, Assert.Single(flags).Code);
        else Assert.Empty(flags);
    }

    [Fact]
    public void GenuineExcerptCanStillFailToSupportInsurerName()
    {
        var flags = Review(Result() with { InsurerName = Found("Example", 1, "Examples of benefits") },
            "Examples of benefits");
        Assert.Equal("InsurerName", Assert.Single(flags).FieldPath);
    }

    [Fact]
    public void CurrencyNormalizationWithoutExplicitLiteralIsReviewedNotRewritten()
    {
        var result = Result() with { Currency = Found("INR", 1, "₹1000") };
        Assert.Equal("Currency", Assert.Single(Review(result, "₹1000")).FieldPath);
        Assert.Equal("INR", result.Currency.Value);
    }

    [Fact]
    public void ConflictAlternativesAreCheckedIndependently()
    {
        var field = new AiField<decimal?>(null, AiValueStatus.Conflicting,
            Alternatives: [new(100, [new(1, "Premium 100")]), new(900, [new(1, "Premium 200")])]);
        var flags = Review(Result() with { PremiumAmount = field }, "Premium 100\nPremium 200");
        Assert.Equal("PremiumAmount.Alternatives[1]", Assert.Single(flags).FieldPath);
        Assert.Null(field.Value);
        Assert.Equal(AiValueStatus.Conflicting, field.Status);
    }

    [Fact]
    public void TextualRuleThatReversesDeductionIsFlagged()
    {
        var s = new AiSurrenderValue(Missing<int?>(), Missing<decimal?>(),
            Missing<AiGuaranteeType?>(), Missing<string>(),
            AdjustmentRule: Found("add previously paid benefits", 1, "deduct previously paid benefits"));
        var flags = Review(Result() with { SurrenderValues = [s] }, "deduct previously paid benefits");
        Assert.Equal(AiQualityReviewCode.RuleTextNotDirectlySupported, Assert.Single(flags).Code);
    }

    [Fact]
    public void EmptyFindingRowsAreNotTreatedAsFacts()
    {
        var result = Result() with
        {
            InsurerName = Found("Example", 1, "Example"),
            Benefits = [new(Missing<AiBenefitType?>(), Missing<AiGuaranteeType?>(),
                Missing<decimal?>(), Missing<int?>(), Missing<string>())],
            SurrenderValues = [new(Missing<int?>(), Missing<decimal?>(),
                Missing<AiGuaranteeType?>(), Missing<string>())],
            Clauses = [new(Missing<string>(), Missing<string>())]
        };
        var flags = Review(result, "Example");
        Assert.Equal(3, flags.Count);
        Assert.All(flags, f => Assert.Equal(AiQualityReviewCode.EmptyFinding, f.Code));
    }

    [Fact]
    public void CallerCancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            AiExtractionQualityReview.Assess(Result(), cancellation.Token));
    }

    [Theory]
    [InlineData("value")]
    [InlineData("excerpt")]
    [InlineData("alternative")]
    [InlineData("issue")]
    public void CommonContractGateRejectsRedactionMarkers(string target)
    {
        var request = new AiPolicyExtractionRequest(7, [new(1, "Example [REDACTED]", "Good", "PdfPig")]);
        var result = Result();
        result = target switch
        {
            "value" => result with { InsurerName = Found("[REDACTED]", 1, "Example") },
            "excerpt" => result with { InsurerName = Found("Example", 1, "Example [REDACTED]") },
            "alternative" => result with
            {
                InsurerName = new(null, AiValueStatus.Ambiguous,
                    Alternatives: [new("[REDACTED]", [new(1, "Example")])])
            },
            _ => result with { Issues = [new("REVIEW", "[REDACTED]", AiIssueSeverity.Warning)] }
        };
        Assert.Contains(AiExtractionContractValidator.ValidateResult(request, result),
            e => e.Contains("redaction markers", StringComparison.OrdinalIgnoreCase));
    }
}
