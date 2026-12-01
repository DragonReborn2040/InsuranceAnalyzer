
using System.Text;
using InsuranceAnalyzer.Application.Documents.Extraction;
using InsuranceAnalyzer.Infrastructure.Documents.Extraction;
using Microsoft.Extensions.Options;

namespace InsuranceAnalyzer.Tests.Documents;

public sealed class HybridPdfTextExtractionServiceTests
{
    [Theory]
    [InlineData(
        "Policy 123",
        "",
        DocumentExtractionSource.PdfPig,
        true)]
    [InlineData(
        "Policy 123",
        "ABC",
        DocumentExtractionSource.PdfPig,
        true)]
    [InlineData(
        "Policy 123",
        "Complete insurance policy details for verification",
        DocumentExtractionSource.PaddleOcr,
        true)]
    [InlineData(
        "This insurance policy contains guaranteed benefits",
        "",
        DocumentExtractionSource.PdfPig,
        false)]
    [InlineData(
        "",
        "",
        DocumentExtractionSource.None,
        true)]
    [InlineData(
    "",
    "Lorem ipsum dolor sit",
    DocumentExtractionSource.PaddleOcr,
    true)]
    [InlineData(
    "",
    "75000",
    DocumentExtractionSource.PaddleOcr,
    true)]
    [InlineData(
    "",
    "@#$%",
    DocumentExtractionSource.None,
    true)]
    public async Task ExtractAsync_SelectsBestAvailableText(
        string nativeText,
        string ocrText,
        DocumentExtractionSource expectedSource,
        bool expectedOcrAttempt)
    {
        var pdfPath = Path.Combine(
            Path.GetTempPath(),
            $"{Guid.NewGuid():N}.pdf");

        try
        {
            CreateTestPdf(pdfPath, nativeText);

            var ocrService = new FakeOcrService(ocrText);

            var validator =
                new DocumentExtractionQualityValidator(
                    Options.Create(
                        new DocumentQualityValidationOptions()));

            var extractor =
                new HybridPdfTextExtractionService(
                    ocrService,
                    validator);

            var result =
                await extractor.ExtractAsync(pdfPath);

            Assert.Equal(1, result.PageCount);

            var page = Assert.Single(result.Pages);

            Assert.Equal(1, page.PageNumber);
            Assert.Equal(expectedSource, page.Source);
            Assert.Equal(expectedOcrAttempt, page.OcrAttempted);
            Assert.NotNull(page.Quality);

            Assert.Equal(
                expectedOcrAttempt ? 1 : 0,
                ocrService.InvocationCount);

            var expectedText = expectedSource switch
            {
                DocumentExtractionSource.PdfPig =>
                    nativeText,

                DocumentExtractionSource.PaddleOcr =>
                    ocrText,

                _ => string.Empty
            };

            Assert.Equal(expectedText, page.Text);

            Assert.Equal(
                expectedText.Length,
                page.CharacterCount);

            Assert.Contains(
                $"===== PAGE 1 [{expectedSource}] =====",
                result.FullText);

            if (expectedSource == DocumentExtractionSource.None)
            {
                Assert.Equal("Missing", page.QualityStatus);
            }

            if (expectedSource == DocumentExtractionSource.PdfPig &&
                nativeText == "Policy 123")
            {
                Assert.Contains(
                    page.QualityWarnings,
                    warning => warning.Code == "SHORT_TEXT");
            }
            if (expectedSource == DocumentExtractionSource.PaddleOcr &&
    ocrText.Count(char.IsLetterOrDigit) < 20)
            {
                Assert.Equal("NeedsReview", page.QualityStatus);

                Assert.Contains(
                    page.QualityWarnings,
                    warning => warning.Code == "SHORT_TEXT");
            }
        }
        finally
        {
            File.Delete(pdfPath);
        }
    }

    private sealed class FakeOcrService(
        string recognizedText) : IPdfPageOcrService
    {
        public int InvocationCount { get; private set; }

        public Task<IReadOnlyDictionary<int, string>>
            ExtractPagesAsync(
                string pdfPath,
                IReadOnlyCollection<int> pageNumbers,
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            InvocationCount++;

            IReadOnlyDictionary<int, string> result =
                pageNumbers.ToDictionary(
                    number => number,
                    _ => recognizedText);

            return Task.FromResult(result);
        }
    }

    // Creates a minimal PDF fixture with selectable native text.
    // Only synthetic ASCII strings are used by these tests.
    private static void CreateTestPdf(
        string path,
        string text)
    {
        var escapedText = text
            .Replace("\\", "\\\\")
            .Replace("(", "\\(")
            .Replace(")", "\\)");

        var stream =
            $"BT /F1 12 Tf 50 700 Td ({escapedText}) Tj ET\n";

        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",

            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",

            "<< /Type /Page /Parent 2 0 R " +
            "/MediaBox [0 0 595 842] " +
            "/Resources << /Font << /F1 4 0 R >> >> " +
            "/Contents 5 0 R >>",

            "<< /Type /Font /Subtype /Type1 " +
            "/BaseFont /Helvetica >>",

            $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\n" +
            $"stream\n{stream}endstream"
        };

        var pdf = new StringBuilder("%PDF-1.4\n");

        var offsets = new List<int>();

        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);

            pdf.Append($"{i + 1} 0 obj\n");
            pdf.Append(objects[i]);
            pdf.Append("\nendobj\n");
        }

        var xrefOffset = pdf.Length;

        pdf.Append($"xref\n0 {objects.Length + 1}\n");
        pdf.Append("0000000000 65535 f \n");

        foreach (var offset in offsets)
        {
            pdf.Append($"{offset:D10} 00000 n \n");
        }

        pdf.Append(
            $"trailer\n<< /Size {objects.Length + 1} " +
            "/Root 1 0 R >>\n");

        pdf.Append($"startxref\n{xrefOffset}\n%%EOF\n");

        File.WriteAllBytes(
            path,
            Encoding.ASCII.GetBytes(pdf.ToString()));
    }
}
