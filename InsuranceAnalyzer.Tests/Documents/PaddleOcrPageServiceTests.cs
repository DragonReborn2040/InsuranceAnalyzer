
using InsuranceAnalyzer.Infrastructure.Documents.Extraction;
using Microsoft.Extensions.Logging.Abstractions;

namespace InsuranceAnalyzer.Tests.Documents;

public sealed class PaddleOcrPageServiceTests
{
    [Fact]
    public async Task RecoverableFailure_ContinuesWithRemainingPages()
    {
        var attemptedPages = new List<int>();

        var result = await PaddleOcrPageService.ProcessPagesAsync(
            new[] { 1, 2, 3 },
            (pageNumber, cancellationToken) =>
            {
                attemptedPages.Add(pageNumber);

                if (pageNumber == 2)
                {
                    throw new InvalidDataException(
                        "Simulated page rendering failure.");
                }

                return Task.FromResult<string?>(
                    $"Recognized text for page {pageNumber}");
            },
            NullLogger.Instance);

        Assert.Equal(new[] { 1, 2, 3 }, attemptedPages);

        Assert.Equal(2, result.Count);
        Assert.True(result.ContainsKey(1));
        Assert.False(result.ContainsKey(2));
        Assert.True(result.ContainsKey(3));

        Assert.Equal(
            "Recognized text for page 1",
            result[1]);

        Assert.Equal(
            "Recognized text for page 3",
            result[3]);
    }

    [Fact]
    public async Task UnexpectedFailure_IsNotSuppressed()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
            {
                await PaddleOcrPageService.ProcessPagesAsync(
                    new[] { 1, 2 },
                    (pageNumber, cancellationToken) =>
                        throw new InvalidOperationException(
                            "Simulated OCR engine failure."),
                    NullLogger.Instance);
            });
    }

    [Fact]
    public async Task Cancellation_DoesNotProcessRemainingPages()
    {
        using var cancellation =
            new CancellationTokenSource();

        var attemptedPages = new List<int>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
            {
                await PaddleOcrPageService.ProcessPagesAsync(
                    new[] { 1, 2, 3 },
                    (pageNumber, cancellationToken) =>
                    {
                        attemptedPages.Add(pageNumber);

                        cancellation.Cancel();

                        cancellationToken
                            .ThrowIfCancellationRequested();

                        return Task.FromResult<string?>(
                            "Recognized text");
                    },
                    NullLogger.Instance,
                    cancellation.Token);
            });

        Assert.Equal(new[] { 1 }, attemptedPages);
    }
}
