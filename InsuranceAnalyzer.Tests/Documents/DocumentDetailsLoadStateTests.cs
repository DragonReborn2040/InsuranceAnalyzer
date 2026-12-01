
using InsuranceAnalyzer.Application.Documents;
using InsuranceAnalyzer.Web.Components.Pages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InsuranceAnalyzer.Tests.Documents;

public sealed class DocumentDetailsLoadStateTests
{
    private static PolicyDocumentDto MakeDocument(int id) =>
        new(
            id,
            1,
            $"POL-{id}",
            "Test User",
            $"Document-{id}.pdf",
            1234,
            "Completed",
            DateTime.UtcNow,
            1,
            "Sample extracted text",
            null);

    private static Task<IReadOnlyList<PolicyDocumentPageDto>>
        EmptyPages(
            int id,
            CancellationToken cancellationToken)
    {
        return Task.FromResult<
            IReadOnlyList<PolicyDocumentPageDto>>(
                Array.Empty<PolicyDocumentPageDto>());
    }

    [Fact]
    public async Task OlderDocumentResponse_CannotOverwriteNewDocument()
    {
        using var state = new DocumentDetailsLoadState();

        var olderResponse =
            new TaskCompletionSource<PolicyDocumentDto?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken olderToken = default;

        // This simulated request deliberately ignores
        // cancellation and returns late.
        var olderTask = state.LoadAsync(
            1,
            (id, token) =>
            {
                olderToken = token;
                return olderResponse.Task;
            },
            EmptyPages,
            NullLogger.Instance);

        await state.LoadAsync(
            2,
            (id, token) =>
                Task.FromResult<PolicyDocumentDto?>(
                    MakeDocument(id)),
            EmptyPages,
            NullLogger.Instance);

        Assert.True(olderToken.IsCancellationRequested);

        olderResponse.SetResult(MakeDocument(1));

        await olderTask;

        Assert.NotNull(state.Document);
        Assert.Equal(2, state.Document!.Id);
        Assert.False(state.IsLoading);
        Assert.Null(state.LoadError);
    }

    [Fact]
    public async Task OlderPageResponse_CannotStopNewLoadingOperation()
    {
        using var state = new DocumentDetailsLoadState();

        var olderPages =
            new TaskCompletionSource<
                IReadOnlyList<PolicyDocumentPageDto>>(
                    TaskCreationOptions
                        .RunContinuationsAsynchronously);

        var newerDocument =
            new TaskCompletionSource<PolicyDocumentDto?>(
                TaskCreationOptions
                    .RunContinuationsAsynchronously);

        var olderTask = state.LoadAsync(
            1,
            (id, token) =>
                Task.FromResult<PolicyDocumentDto?>(
                    MakeDocument(id)),
            (id, token) => olderPages.Task,
            NullLogger.Instance);

        var newerTask = state.LoadAsync(
            2,
            (id, token) => newerDocument.Task,
            EmptyPages,
            NullLogger.Instance);

        olderPages.SetResult(
            Array.Empty<PolicyDocumentPageDto>());

        await olderTask;

        // Document 2 is still loading.
        Assert.True(state.IsLoading);
        Assert.Null(state.Document);
        Assert.Null(state.Details);

        newerDocument.SetResult(MakeDocument(2));

        await newerTask;

        Assert.Equal(2, state.Document!.Id);
        Assert.NotNull(state.Details);
        Assert.False(state.IsLoading);
    }

    [Fact]
    public async Task LoadingException_IsLoggedWithoutExposingDetails()
    {
        using var state = new DocumentDetailsLoadState();

        var logger = new RecordingLogger();

        await state.LoadAsync(
            42,
            (id, token) =>
                Task.FromException<PolicyDocumentDto?>(
                    new InvalidOperationException(
                        "Sensitive database exception details")),
            EmptyPages,
            logger);

        Assert.False(state.IsLoading);
        Assert.Null(state.Document);
        Assert.Null(state.Details);

        Assert.NotNull(state.LoadError);

        Assert.DoesNotContain(
            "Sensitive",
            state.LoadError!);

        var entry = Assert.Single(logger.Entries);

        Assert.Equal(LogLevel.Error, entry.Level);

        Assert.IsType<InvalidOperationException>(
            entry.Exception);

        Assert.Contains("42", entry.Message);
    }

    [Fact]
    public async Task Disposal_CancelsAndIgnoresOutstandingRequest()
    {
        using var state = new DocumentDetailsLoadState();

        var response =
            new TaskCompletionSource<PolicyDocumentDto?>(
                TaskCreationOptions
                    .RunContinuationsAsynchronously);

        CancellationToken requestToken = default;

        var task = state.LoadAsync(
            1,
            (id, token) =>
            {
                requestToken = token;

                // Deliberately ignore cancellation.
                return response.Task;
            },
            EmptyPages,
            NullLogger.Instance);

        state.Dispose();

        Assert.True(requestToken.IsCancellationRequested);

        response.SetResult(MakeDocument(1));

        await task;

        Assert.Null(state.Document);
        Assert.Null(state.Details);
        Assert.Null(state.LoadError);
    }

    [Fact]
    public async Task MissingDocument_DoesNotLoadPages()
    {
        using var state = new DocumentDetailsLoadState();

        var pageRequests = 0;

        await state.LoadAsync(
            100,
            (id, token) =>
                Task.FromResult<PolicyDocumentDto?>(null),
            (id, token) =>
            {
                pageRequests++;
                return EmptyPages(id, token);
            },
            NullLogger.Instance);

        Assert.Equal(0, pageRequests);

        Assert.False(state.IsLoading);
        Assert.Null(state.Document);
        Assert.Null(state.Details);
        Assert.Null(state.LoadError);
    }

    private sealed class RecordingLogger : ILogger
    {
        public sealed record Entry(
            LogLevel Level,
            string Message,
            Exception? Exception);

        public List<Entry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(
            TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(
                new Entry(
                    logLevel,
                    formatter(state, exception),
                    exception));
        }
    }
}
