using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;

namespace InsuranceAnalyzer.Tests.Persistence;

public sealed class AiProposalJsonTests
{
    private static AiField<T> Missing<T>() => new(default, AiValueStatus.Missing);
    private static AiPolicyExtractionResult Proposal() => new(
        7, "OpenAI", AiExtractionStatus.NeedsReview,
        Missing<string>(),
        new("Example Life", AiValueStatus.Extracted, 0.85m, [new(1, "Insurer: Example Life")]),
        Missing<int?>(), [],
        [new(new(5, AiValueStatus.Extracted, Sources: [new(2, "Year 5")]),
            new(null, AiValueStatus.Conflicting, Alternatives:
                [new(250000m, [new(2, "GSV INR 250000")]), new(310000m, [new(3, "GSV INR 310000")])]),
            new(AiGuaranteeType.Guaranteed, AiValueStatus.Extracted, Sources: [new(2, "Guaranteed")]),
            new("after five premiums", AiValueStatus.Extracted, Sources: [new(2, "after five premiums")]))],
        [], [new("REVIEW", "Conflicting surrender values", AiIssueSeverity.Warning, [new(3)])],
        CommencementDate: new(new DateOnly(2025, 1, 1), AiValueStatus.Extracted, Sources: [new(1, "2025-01-01")]),
        Usage: new(new(100, 20, null, 120), 0.002m, 0.001m));

    [Fact]
    public void VersionedProposalRoundTripPreservesUncertaintyWithoutUsage()
    {
        var source = Proposal();
        var json = AiProposalJson.Encode(source);
        var result = AiProposalJson.Decode(AiProposalJson.ContractVersion, json);
        Assert.Equal(source.DocumentId, result.DocumentId);
        Assert.Equal(AiExtractionStatus.NeedsReview, result.Status);
        Assert.Equal(AiValueStatus.Missing, result.PolicyNumber.Status);
        Assert.Null(result.PolicyNumber.Value);
        Assert.Equal(0.85m, result.InsurerName.Confidence);
        Assert.Equal(new DateOnly(2025, 1, 1), result.CommencementDate!.Value);
        var amount = Assert.Single(result.SurrenderValues).Amount;
        Assert.Equal(AiValueStatus.Conflicting, amount.Status);
        Assert.Null(amount.Value);
        Assert.Collection(amount.Alternatives!,
            a => { Assert.Equal(250000m, a.Value); Assert.Equal(2, Assert.Single(a.Sources).PageNumber); },
            a => { Assert.Equal(310000m, a.Value); Assert.Equal("GSV INR 310000", Assert.Single(a.Sources).Excerpt); });
        Assert.Equal(AiIssueSeverity.Warning, Assert.Single(result.Issues).Severity);
        Assert.Null(result.Usage);
        Assert.DoesNotContain("\"Usage\"", json);
        Assert.Contains("\"Conflicting\"", json);
    }

    [Fact]
    public void EvidenceLocationsPreservePathsOrdinalsAndPhysicalPages()
    {
        var source = Proposal() with
        {
            InsurerName = new("Example Life", AiValueStatus.Extracted,
                Sources: [new(1, "Example Life"), new(3, "Example Life")])
        };
        var evidence = AiProposalJson.EvidenceLocations(source);
        Assert.Contains(new AiEvidenceLocation("InsurerName", 0, 1), evidence);
        Assert.Contains(new AiEvidenceLocation("InsurerName", 1, 3), evidence);
        Assert.Contains(new AiEvidenceLocation("SurrenderValues[0].Amount.Alternatives[0]", 0, 2), evidence);
        Assert.Contains(new AiEvidenceLocation("SurrenderValues[0].Amount.Alternatives[1]", 0, 3), evidence);
        Assert.Contains(new AiEvidenceLocation("Issues[0]", 0, 3), evidence);
        Assert.DoesNotContain(evidence, e => e.FieldPath == "PolicyNumber");
        Assert.Equal(evidence.Count, evidence.Select(e => (e.FieldPath, e.SourceOrdinal)).Distinct().Count());
    }

    [Theory]
    [InlineData("Mock", AiExtractionStatus.NoFindings)]
    [InlineData("OpenAI", AiExtractionStatus.Failed)]
    public void MockAndFailedResultsCannotBeEncodedAsProposals(string provider, AiExtractionStatus status)
    {
        Assert.Throws<InvalidOperationException>(() =>
            AiProposalJson.Encode(Proposal() with { Provider = provider, Status = status }));
    }

    [Fact]
    public void NoFindingsIsDistinctFromVerifiedOrFailed()
    {
        var proposal = new AiPolicyExtractionResult(7, "OpenAI", AiExtractionStatus.NoFindings,
            Missing<string>(), Missing<string>(), Missing<int?>(), [], [], [], []);
        var result = AiProposalJson.Decode(AiProposalJson.ContractVersion, AiProposalJson.Encode(proposal));
        Assert.Equal(AiExtractionStatus.NoFindings, result.Status);
        Assert.Empty(result.SurrenderValues);
        Assert.Empty(AiProposalJson.EvidenceLocations(result));
    }

    [Fact]
    public void UnknownContractVersionFailsClosed()
    {
        Assert.Throws<NotSupportedException>(() => AiProposalJson.Decode(999, AiProposalJson.Encode(Proposal())));
    }
}
