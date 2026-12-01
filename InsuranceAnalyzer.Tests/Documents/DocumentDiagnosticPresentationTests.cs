
using InsuranceAnalyzer.Application.Documents;
using InsuranceAnalyzer.Application.Documents.Extraction;
using InsuranceAnalyzer.Web.Components.Shared;

namespace InsuranceAnalyzer.Tests.Documents;

public sealed class DocumentDiagnosticPresentationTests
{
    private static PolicyDocumentDto MakeDocument(
        string status = "Completed",
        int pageCount = 1,
        string? processingError = null)
    {
        return new PolicyDocumentDto(
            1,
            1,
            "POL-1",
            "Test User",
            "test.pdf",
            1234,
            status,
            DateTime.UtcNow,
            pageCount,
            null,
            processingError);
    }

    private static DocumentDetailsProjection.Page Page(
        int number,
        string source,
        string text,
        bool? ocrAttempted,
        string qualityStatus,
        bool persisted = true)
    {
        return new DocumentDetailsProjection.Page(
            number,
            text,
            source,
            text.Length,
            ocrAttempted,
            qualityStatus,
            [],
            persisted);
    }

    private static DocumentDiagnosticPresentation.Item Find(
        IReadOnlyList<DocumentDiagnosticPresentation.Item> items,
        string label)
    {
        return Assert.Single(
            items.Where(x => x.Label == label));
    }

    [Fact]
    public void NativePdf_OcrNotRequired_IsNeutral()
    {
        var details =
            new DocumentDetailsProjection.Result(
                [
                    Page(
                        1, "PdfPig",
                        "Readable native text",
                        false, "Good")
                ],
                true);

        var items =
            DocumentDiagnosticPresentation.Create(
                MakeDocument(),
                details);

        var ocr = Find(items, "OCR text accepted");

        Assert.Equal("Not required", ocr.Value);

        Assert.Equal(
            DiagnosticSeverity.Neutral,
            ocr.Severity);

        Assert.Equal(
            DiagnosticSeverity.Success,
            Find(items, "Text extraction").Severity);
    }

    [Fact]
    public void FailedOcr_IsNotShownAsSuccessful()
    {
        var details =
            new DocumentDetailsProjection.Result(
                [
                    Page(
                        1, "None", "",
                        true, "Missing")
                ],
                true);

        var items =
            DocumentDiagnosticPresentation.Create(
                MakeDocument("Failed"),
                details);

        var ocr = Find(items, "OCR text accepted");

        Assert.Equal("0 of 1 page(s)", ocr.Value);

        Assert.Equal(
            DiagnosticSeverity.Failure,
            ocr.Severity);

        Assert.Equal(
            DiagnosticSeverity.Failure,
            Find(items, "Text extraction").Severity);

        Assert.Equal(
            DiagnosticSeverity.Failure,
            Find(items, "Missing text").Severity);

        Assert.Equal(
            DiagnosticSeverity.Neutral,
            Find(items, "Processing errors").Severity);
    }

    [Fact]
    public void PartialExtraction_UsesWarning()
    {
        var details =
            new DocumentDetailsProjection.Result(
                [
                    Page(
                        1, "PaddleOcr",
                        "Recognized text",
                        true, "Good"),

                    Page(
                        2, "None", "",
                        true, "Missing")
                ],
                true);

        var items =
            DocumentDiagnosticPresentation.Create(
                MakeDocument("PartiallyCompleted", 2),
                details);

        Assert.Equal(
            DiagnosticSeverity.Warning,
            Find(items, "Text extraction").Severity);

        Assert.Equal(
            DiagnosticSeverity.Warning,
            Find(items, "OCR text accepted").Severity);

        Assert.Equal(
            "1 of 2 page(s)",
            Find(items, "OCR text accepted").Value);
    }

    [Fact]
    public void LegacyDocument_DoesNotClaimKnownOcrResults()
    {
        var details =
            new DocumentDetailsProjection.Result(
                [
                    Page(
                        1, "PaddleOcr",
                        "Historical text",
                        null, "NotEvaluated", false)
                ],
                false);

        var items =
            DocumentDiagnosticPresentation.Create(
                MakeDocument(),
                details);

        Assert.Equal(
            "Unknown (legacy)",
            Find(items, "OCR text accepted").Value);

        Assert.Equal(
            DiagnosticSeverity.Neutral,
            Find(items, "OCR text accepted").Severity);

        Assert.Equal(
            DiagnosticSeverity.Neutral,
            Find(items, "Needs review").Severity);
    }

    [Fact]
    public void IncompleteRecords_DoNotClaimCompleteTotals()
    {
        var details =
            new DocumentDetailsProjection.Result(
                [
                    Page(
                        1, "PdfPig",
                        "Available text",
                        false, "Good")
                ],
                false)
            {
                HasIncompletePersistedDiagnostics = true
            };

        var items =
            DocumentDiagnosticPresentation.Create(
                MakeDocument("Completed", 3),
                details);

        Assert.Equal(
            DiagnosticSeverity.Warning,
            Find(items, "Text extraction").Severity);

        Assert.Equal(
            "Unknown (incomplete)",
            Find(items, "OCR text accepted").Value);

        Assert.Equal(
            "Incomplete",
            Find(items, "Missing text").Value);

        Assert.Contains(
            "(available)",
            Find(items, "Characters extracted").Value);
    }

    [Fact]
    public void PageWarningSeverity_MapsErrorsAndWarningsCorrectly()
    {
        Assert.Equal(
            DiagnosticSeverity.Failure,
            DocumentDiagnosticPresentation
                .GetWarningSeverity("Error"));

        Assert.Equal(
            DiagnosticSeverity.Warning,
            DocumentDiagnosticPresentation
                .GetWarningSeverity("Warning"));

        Assert.Equal(
            DiagnosticSeverity.Neutral,
            DocumentDiagnosticPresentation
                .GetWarningSeverity("Information"));
    }
}
