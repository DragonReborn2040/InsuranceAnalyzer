using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Application.Documents;
using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Infrastructure.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class AiInputPreparationTests
{
    private static PolicyDocumentDto Document(string status = "Completed", int? count = 2) =>
        new(12, 4, "POL-123", "Jane A. Doe", "private.pdf", 100, status,
            DateTime.UtcNow, count, "Combined text must never be used", null);

    private static PolicyDocumentPageDto Page(int number, string text = "Maturity benefit 5000",
        string quality = "Good", string source = "PdfPig", int documentId = 12) =>
        new(number, documentId, number, source, text, text.Length, text.Length,
            0, 0, quality, source == "PaddleOcr", []);

    [Theory]
    [InlineData("Completed")]
    [InlineData("CompletedHybrid")]
    public void CompletedDocumentProducesOrderedUnauthorisedRequest(string status)
    {
        var result = AiInputPreparationService.Prepare(Document(status),
            [Page(2, source: "PaddleOcr"), Page(1)]);
        Assert.Equal(AiInputEligibility.Ready, result.Eligibility);
        Assert.Equal(2, result.UsablePages);
        Assert.Equal(new[] { 1, 2 }, result.Request!.Pages.Select(p => p.PageNumber));
        Assert.Equal("PaddleOcr", result.Request.Pages[1].ExtractionSource);
        Assert.False(result.Request.ExternalAiAuthorized);
        var json = PolicyExtractionPrompt.BuildUserContent(result.Request);
        Assert.DoesNotContain("private.pdf", json);
        Assert.DoesNotContain("Combined text", json);
    }

    [Theory]
    [InlineData("Processing")]
    [InlineData("Failed")]
    [InlineData("Unknown")]
    public void IneligibleStatusProducesNoRequest(string status)
    {
        var result = AiInputPreparationService.Prepare(Document(status), [Page(1), Page(2)]);
        Assert.Equal(AiInputEligibility.ProcessingIncomplete, result.Eligibility);
        Assert.Null(result.Request);
    }

    [Fact]
    public void MissingPageRecordsAreNotSilentlyIgnored()
    {
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(), [Page(1)]).Eligibility);
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(), [Page(1), Page(1)]).Eligibility);
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(), [Page(1), Page(3)]).Eligibility);
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(), [Page(1), Page(2, documentId: 99)]).Eligibility);
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(count: null), []).Eligibility);
        Assert.Equal(AiInputEligibility.InvalidPageRecords,
            AiInputPreparationService.Prepare(Document(), [Page(1), Page(2, quality: "Unknown")]).Eligibility);
    }

    [Fact]
    public void PartialDocumentRetainsPhysicalPageReferencesAndRequiresReview()
    {
        var result = AiInputPreparationService.Prepare(Document("PartiallyCompleted"),
            [Page(2, "private unusable text", "Missing"), Page(1)]);
        Assert.Equal(AiInputEligibility.ReadyWithReview, result.Eligibility);
        Assert.Equal(1, result.UsablePages);
        Assert.Equal(1, result.MissingPages);
        Assert.Equal(2, result.Request!.Pages[1].PageNumber);
        Assert.Equal("", result.Request.Pages[1].Text);
        Assert.Equal("Missing", result.Request.Pages[1].QualityStatus);
        Assert.Equal("NeedsReview", result.Request.Pages[0].QualityStatus);
    }

    [Fact]
    public void KnownIdentifiersAreMaskedWithoutMutatingSourceRecords()
    {
        var page = Page(1, "JANE A.\nDOE\nPOL-123\nMaturity benefit 5000\nEmail: jane@example.com");
        var result = AiInputPreparationService.Prepare(Document(), [page, Page(2)]);
        Assert.Equal(AiInputEligibility.ReadyWithReview, result.Eligibility);
        Assert.Equal(1, result.RedactedPages);
        var text = result.Request!.Pages[0].Text;
        Assert.DoesNotContain("POL-123", text);
        Assert.DoesNotContain("JANE A.", text);
        Assert.DoesNotContain("jane@example.com", text);
        Assert.Contains("Maturity benefit 5000", text);
        Assert.Contains("POL-123", page.ExtractedText);
        Assert.Equal("NeedsReview", result.Request.Pages[0].QualityStatus);
        Assert.Equal(text, PolicyPrivacy.Redact(result.Request).Pages[0].Text);
    }

    [Fact]
    public void AllMissingOrFullyMaskedPagesAreIneligible()
    {
        var result = AiInputPreparationService.Prepare(Document(),
            [Page(1, "POL-123"), Page(2, "hidden text", "Missing")]);
        Assert.Equal(AiInputEligibility.NoUsableText, result.Eligibility);
        Assert.Null(result.Request);
        Assert.Equal(2, result.MissingPages);
    }

    [Theory]
    [InlineData("PaddleOcr", "PaddleOcr")]
    [InlineData("PaddleOCR", "PaddleOcr")]
    [InlineData("PdfPig", "PdfPig")]
    [InlineData("unknown private metadata", "Other")]
    public void SourceMappingPreservesSupportedProvenance(string source, string expected)
    {
        Assert.Equal(expected, PolicyPrivacy.NormalizeSource(source));
    }

    [Fact]
    public void UnknownSourceAndUncertainPageRequireReview()
    {
        var result = AiInputPreparationService.Prepare(Document(),
            [Page(1, source: "arbitrary source"), Page(2, quality: "NotEvaluated")]);
        Assert.Equal(AiInputEligibility.ReadyWithReview, result.Eligibility);
        Assert.Equal("Other", result.Request!.Pages[0].ExtractionSource);
        Assert.Equal("NeedsReview", result.Request.Pages[0].QualityStatus);
    }

    [Fact]
    public void MaskedEditsStillChangeSourceFingerprint()
    {
        var document = Document();
        var first = AiInputPreparationService.Prepare(document, [Page(1, "Email: first@example.com\nMaturity benefit 5000"), Page(2)]);
        var second = AiInputPreparationService.Prepare(document, [Page(1, "Email: second@example.com\nMaturity benefit 5000"), Page(2)]);
        Assert.Equal(PolicyExtractionPrompt.BuildUserContent(first.Request!),
            PolicyExtractionPrompt.BuildUserContent(second.Request!));
        Assert.NotNull(first.Request!.SourceFingerprint);
        Assert.NotEqual(first.Request.SourceFingerprint, second.Request!.SourceFingerprint);
    }

    [Fact]
    public async Task DocumentReaderSkipsPagesWhenDocumentAbsentOrProcessing()
    {
        var reader = new Reader(null);
        var service = new AiInputPreparationService(reader);
        Assert.Equal(AiInputEligibility.DocumentNotFound, (await service.PrepareAsync(12)).Eligibility);
        Assert.Equal(0, reader.PageReads);
        reader.Document = Document("Processing");
        Assert.Equal(AiInputEligibility.ProcessingIncomplete, (await service.PrepareAsync(12)).Eligibility);
        Assert.Equal(0, reader.PageReads);
        reader.Document = Document();
        Assert.Equal(AiInputEligibility.Ready, (await service.PrepareAsync(12)).Eligibility);
        Assert.Equal(1, reader.PageReads);
    }

    [Fact]
    public async Task CancellationPreventsDocumentRead()
    {
        var reader = new Reader(Document());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AiInputPreparationService(reader).PrepareAsync(12, cts.Token));
        Assert.Equal(0, reader.DocumentReads);
    }

    private sealed class Reader(PolicyDocumentDto? document) : IPolicyDocumentService
    {
        public PolicyDocumentDto? Document { get; set; } = document;
        public int DocumentReads { get; private set; }
        public int PageReads { get; private set; }
        public Task<PolicyDocumentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            DocumentReads++;
            return Task.FromResult(Document);
        }
        public Task<IReadOnlyList<PolicyDocumentPageDto>> GetPagesAsync(int documentId,
            CancellationToken cancellationToken = default)
        {
            PageReads++;
            return Task.FromResult<IReadOnlyList<PolicyDocumentPageDto>>([Page(1), Page(2)]);
        }
        public Task<IReadOnlyList<PolicyDocumentDto>> GetAllAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<PolicyDocument> UploadAsync(int insurancePolicyId, string originalFileName,
            string contentType, long fileSizeBytes, Stream content, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<PolicyDocumentFile?> GetFileAsync(int id, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task DeleteAsync(int id, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
