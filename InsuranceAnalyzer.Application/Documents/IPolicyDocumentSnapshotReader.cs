namespace InsuranceAnalyzer.Application.Documents;

// Read-only consistent snapshot for AI preparation; does not lock across a network call.
public interface IPolicyDocumentSnapshotReader
{
    Task<(PolicyDocumentDto? Document, IReadOnlyList<PolicyDocumentPageDto> Pages)> ReadAiSnapshotAsync(
        int documentId, CancellationToken cancellationToken = default);
}
