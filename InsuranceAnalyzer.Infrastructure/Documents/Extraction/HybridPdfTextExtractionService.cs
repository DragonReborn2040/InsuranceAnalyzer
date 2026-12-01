
using System.Text;
using InsuranceAnalyzer.Application.Documents.Extraction;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace InsuranceAnalyzer.Infrastructure.Documents.Extraction;

public sealed class HybridPdfTextExtractionService
{
    private const int MinimumMeaningfulCharacters = 20;

    private readonly IPdfPageOcrService _ocrService;
    private readonly IDocumentExtractionQualityValidator _qualityValidator;

    public HybridPdfTextExtractionService(
        IPdfPageOcrService ocrService,
        IDocumentExtractionQualityValidator qualityValidator)
    {
        _ocrService = ocrService ??
            throw new ArgumentNullException(nameof(ocrService));

        _qualityValidator = qualityValidator ??
            throw new ArgumentNullException(nameof(qualityValidator));
    }

    public async Task<DocumentExtractionResult> ExtractAsync(
        string pdfPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);

        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException(
                "PDF document was not found.",
                pdfPath);
        }

        var pages = new List<DocumentPageExtractionResult>();

        // PASS 1
        // Preserve readable native text, including short text.
        using (var document = PdfDocument.Open(pdfPath))
        {
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();

                string text;

                try
                {
                    text = ContentOrderTextExtractor.GetText(page);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    text = string.Empty;
                }

                text = NormalizeText(text);

                var hasReadableText =
                    ContainsReadableText(text);

                pages.Add(new DocumentPageExtractionResult
                {
                    PageNumber = page.Number,

                    Text = hasReadableText
                        ? text
                        : string.Empty,

                    Source = hasReadableText
                        ? DocumentExtractionSource.PdfPig
                        : DocumentExtractionSource.None,

                    OcrAttempted = false
                });
            }
        }

        // PASS 2
        // Attempt OCR for empty pages and pages with short
        // native text. Preserve native text as a fallback.
        var pagesNeedingOcr = pages
            .Where(page => RequiresOcr(page.Text))
            .Select(page => page.PageNumber)
            .ToArray();

        if (pagesNeedingOcr.Length > 0)
        {
            var ocrResults =
                await _ocrService.ExtractPagesAsync(
                    pdfPath,
                    pagesNeedingOcr,
                    cancellationToken);

            var pendingOcrPages =
                pagesNeedingOcr.ToHashSet();

            for (int i = 0; i < pages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var page = pages[i];

                if (!pendingOcrPages.Contains(page.PageNumber))
                    continue;

                var text = page.Text;
                var source = page.Source;

                if (ocrResults.TryGetValue(
                        page.PageNumber,
                        out var rawOcrText))
                {
                    var ocrText =
                        NormalizeText(rawOcrText);

                    // Accept readable short OCR text when native text
                    // is unavailable. Otherwise, prefer native text
                    // unless OCR meets the existing quality threshold.
                    if (ContainsReadableText(ocrText) &&
                        (!ContainsReadableText(text) ||
                         MeetsMeaningfulTextThreshold(ocrText)))
                    {
                        text = ocrText;
                        source = DocumentExtractionSource.PaddleOcr;
                    }
                }

                pages[i] = new DocumentPageExtractionResult
                {
                    PageNumber = page.PageNumber,
                    Text = text,
                    Source = source,
                    OcrAttempted = true
                };
            }
        }

        // PASS 3
        // Validate every extracted page.
        var validatedPages =
            new List<DocumentPageExtractionResult>(pages.Count);

        foreach (var page in pages.OrderBy(x => x.PageNumber))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var quality = _qualityValidator.Validate(page);

            validatedPages.Add(new DocumentPageExtractionResult
            {
                PageNumber = page.PageNumber,
                Text = page.Text,
                Source = page.Source,
                OcrAttempted = page.OcrAttempted,
                Quality = quality
            });
        }

        // PASS 4
        // Reconstruct combined text in original page order.
        return new DocumentExtractionResult
        {
            PageCount = validatedPages.Count,
            Pages = validatedPages,
            FullText = BuildFullText(validatedPages)
        };
    }

    private static bool ContainsReadableText(string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               text.Any(char.IsLetterOrDigit);
    }

    private static bool MeetsMeaningfulTextThreshold(
        string? text)
    {
        return !string.IsNullOrWhiteSpace(text) &&
               text.Count(char.IsLetterOrDigit) >=
                   MinimumMeaningfulCharacters;
    }

    private static bool RequiresOcr(string? text)
    {
        return !MeetsMeaningfulTextThreshold(text);
    }

    private static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        return text.Replace("\0", string.Empty).Trim();
    }

    private static string BuildFullText(
        IEnumerable<DocumentPageExtractionResult> pages)
    {
        var builder = new StringBuilder();

        foreach (var page in pages.OrderBy(x => x.PageNumber))
        {
            if (builder.Length > 0)
            {
                builder.AppendLine();
                builder.AppendLine();
            }

            builder.AppendLine(
                $"===== PAGE {page.PageNumber} [{page.Source}] =====");

            builder.AppendLine();

            if (string.IsNullOrWhiteSpace(page.Text))
            {
                builder.AppendLine("[No text extracted]");
            }
            else
            {
                builder.Append(page.Text);
            }
        }

        return builder.ToString().Trim();
    }
}
