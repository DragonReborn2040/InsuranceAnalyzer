
using InsuranceAnalyzer.Application.Documents.Extraction;
using InsuranceAnalyzer.Infrastructure.Documents.Extraction;
using Microsoft.Extensions.Options;
using Xunit;

namespace InsuranceAnalyzer.Tests.Documents;

/// <summary>
/// Runs only when explicitly enabled through an
/// environment variable.
/// </summary>
public sealed class ManualOcrFactAttribute : FactAttribute
{
    public ManualOcrFactAttribute()
    {
        var enabled = Environment.GetEnvironmentVariable(
            "INSURANCE_ANALYZER_RUN_MANUAL_OCR");

        if (!string.Equals(
                enabled,
                "1",
                StringComparison.Ordinal))
        {
            Skip =
                "Manual OCR test disabled. " +
                "Set INSURANCE_ANALYZER_RUN_MANUAL_OCR=1 " +
                "and INSURANCE_ANALYZER_TEST_PDF to " +
                "an existing PDF path.";
        }
    }
}

public sealed class HybridPdfManualIntegrationTests
{
    [ManualOcrFact]
    public async Task SampleHybridPdf_ExtractsDiagnostics()
    {
        var pdfPath = Environment.GetEnvironmentVariable(
            "INSURANCE_ANALYZER_TEST_PDF");

        Assert.False(
            string.IsNullOrWhiteSpace(pdfPath),
            "Set INSURANCE_ANALYZER_TEST_PDF " +
            "to the full path of a test PDF.");

        Assert.True(
            Path.IsPathFullyQualified(pdfPath!),
            "The test PDF path must be absolute.");

        Assert.True(
            File.Exists(pdfPath),
            $"Test PDF not found: {pdfPath}");

        var validator =
            new DocumentExtractionQualityValidator(
                Options.Create(
                    new DocumentQualityValidationOptions()));

        var ocrService = new PaddleOcrPageService();

        var extractor =
            new HybridPdfTextExtractionService(
                ocrService,
                validator);

        var result = await extractor.ExtractAsync(pdfPath!);

        Assert.True(result.PageCount > 0);
        Assert.Equal(result.PageCount, result.Pages.Count);
        Assert.Equal(0, result.NotEvaluatedPageCount);

        Assert.All(result.Pages, page =>
        {
            Assert.NotNull(page.Quality);
        });

        Assert.All(
            result.Pages.Where(x =>
                x.Source == DocumentExtractionSource.PaddleOcr),
            page => Assert.True(page.OcrAttempted));

        Assert.All(
            result.Pages.Where(x =>
                x.Source == DocumentExtractionSource.None),
            page =>
            {
                Assert.Equal(0, page.CharacterCount);
                Assert.Equal("Missing", page.QualityStatus);
                Assert.True(page.OcrAttempted);
            });

        foreach (var page in result.Pages)
        {
            Console.WriteLine(
                $"Page {page.PageNumber}: " +
                $"Source={page.Source}, " +
                $"OCR={page.OcrAttempted}, " +
                $"Characters={page.CharacterCount}, " +
                $"Quality={page.QualityStatus}, " +
                $"Warnings={string.Join(",",
                    page.QualityWarnings.Select(x => x.Code))}");
        }
    }
}
