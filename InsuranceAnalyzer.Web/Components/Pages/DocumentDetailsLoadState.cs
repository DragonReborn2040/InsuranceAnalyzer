
using InsuranceAnalyzer.Application.Documents;
using Microsoft.Extensions.Logging;

namespace InsuranceAnalyzer.Web.Components.Pages;

/// <summary>
/// Controls the loading lifecycle of a single
/// DocumentDetails component.
/// Accessed through the Blazor synchronization context.
/// </summary>
public sealed class DocumentDetailsLoadState : IDisposable
{
    private CancellationTokenSource? _activeRequest;
    private bool _disposed;

    public PolicyDocumentDto? Document { get; private set; }

    public DocumentDetailsProjection.Result? Details
    { get; private set; }

    public bool IsLoading { get; private set; } = true;

    public string? LoadError { get; private set; }

    public async Task LoadAsync(
        int documentId,
        Func<int, CancellationToken, Task<PolicyDocumentDto?>>
            getDocument,
        Func<int, CancellationToken,
            Task<IReadOnlyList<PolicyDocumentPageDto>>> getPages,
        ILogger logger)
    {
        if (_disposed)
            return;

        var previousRequest = _activeRequest;

        var request = new CancellationTokenSource();

        // Register the new request before cancelling
        // the previous request.
        _activeRequest = request;

        IsLoading = true;
        LoadError = null;
        Document = null;
        Details = null;

        try
        {
            previousRequest?.Cancel();

            var token = request.Token;

            var loadedDocument =
                await getDocument(documentId, token);

            // Ignore results from an outdated request.
            if (!IsCurrentRequest(request))
                return;

            if (loadedDocument is null)
                return;

            var loadedPages =
                await getPages(documentId, token);

            if (!IsCurrentRequest(request))
                return;

            var loadedDetails =
                DocumentDetailsProjection.Create(
                    loadedDocument,
                    loadedPages);

            // Publish the document and its diagnostics
            // together, only after loading is complete.
            Document = loadedDocument;
            Details = loadedDetails;
        }
        catch (OperationCanceledException)
            when (request.IsCancellationRequested)
        {
            // Navigation cancellation is expected.
            // Do not show it as a loading error.
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Unable to load document details. " +
                "DocumentId={DocumentId}",
                documentId);

            if (!IsCurrentRequest(request))
                return;

            Document = null;
            Details = null;

            // Never expose exception details in the UI.
            LoadError =
                "Unable to load document details. " +
                "Check the application logs and try again.";
        }
        finally
        {
            // An earlier request must not change the
            // loading state of the current request.
            if (ReferenceEquals(_activeRequest, request))
            {
                _activeRequest = null;
                IsLoading = false;
            }

            request.Dispose();
        }
    }

    private bool IsCurrentRequest(
        CancellationTokenSource request)
    {
        return !_disposed &&
               ReferenceEquals(_activeRequest, request) &&
               !request.IsCancellationRequested;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        var request = _activeRequest;

        // Invalidate before requesting cancellation.
        _activeRequest = null;

        // The corresponding LoadAsync method owns
        // disposal of its cancellation token source.
        request?.Cancel();
    }
}
