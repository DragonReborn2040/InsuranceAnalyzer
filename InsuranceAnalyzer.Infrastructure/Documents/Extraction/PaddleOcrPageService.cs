
using InsuranceAnalyzer.Application.Documents.Extraction;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PaddleOcrNet.Models;
using PaddleOcrNet.Pdf;
using PaddleOcrNet.Services;

namespace InsuranceAnalyzer.Infrastructure.Documents.Extraction;

public sealed class PaddleOcrPageService : IPdfPageOcrService
{
    private readonly ILogger<PaddleOcrPageService> _logger;

    public PaddleOcrPageService(
        ILogger<PaddleOcrPageService>? logger = null)
    {
        _logger = logger ??
            NullLogger<PaddleOcrPageService>.Instance;
    }

    public async Task<IReadOnlyDictionary<int, string>>
        ExtractPagesAsync(
            string pdfPath,
            IReadOnlyCollection<int> pageNumbers,
            CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (pageNumbers.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        // Initialize once for the document.
        // Initialization failures remain fatal.
        await using var ocr = new PaddleOcrService();

        return await ProcessPagesAsync(
            pageNumbers,
            async (pageNumber, token) =>
            {
                var options = new PdfOcrOptions
                {
                    TextLayer = PdfTextLayerMode.Ignore,
                    PageRange = pageNumber.ToString(),
                    Dpi = 200
                };

                string? extractedText = null;

                await foreach (var page in
                    ocr.ExtractTextFromPdfPagesAsync(
                        pdfPath,
                        OcrLanguage.English,
                        pdfOptions: options)
                    .WithCancellation(token))
                {
                    extractedText =
                        page.Ocr.FullText?.Trim()
                        ?? string.Empty;
                }

                return extractedText;
            },
            _logger,
            cancellationToken);
    }

    internal static async Task<IReadOnlyDictionary<int, string>>
        ProcessPagesAsync(
            IReadOnlyCollection<int> pageNumbers,
            Func<int, CancellationToken, Task<string?>> extractPage,
            ILogger logger,
            CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<int, string>();

        foreach (var pageNumber in pageNumbers
                     .Distinct()
                     .OrderBy(x => x))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var text = await extractPage(
                    pageNumber,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                if (text is not null)
                {
                    result[pageNumber] = text;
                }
            }
            catch (OperationCanceledException)
            {
                // Cancellation must never become
                // a successful partial extraction.
                throw;
            }
            catch (Exception ex)
                when (IsRecoverablePageFailure(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Intentionally omit the failed page from
                // the result. The hybrid extractor will
                // retain readable native text, if available.
                logger.LogWarning(
                    "OCR failed for page {PageNumber}. " +
                    "ExceptionType={ExceptionType}. " +
                    "Continuing with remaining pages.",
                    pageNumber,
                    ex.GetType().Name);
            }
        }

        return result;
    }

    private static bool IsRecoverablePageFailure(
        Exception exception)
    {
        return exception is InvalidDataException ||
               (exception is IOException &&
                exception is not FileNotFoundException &&
                exception is not DirectoryNotFoundException);
    }
}
