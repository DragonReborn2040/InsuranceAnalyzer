using System.Text.Json;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Application.Documents;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class AiInputPreparationService(IPolicyDocumentService documents)
    : IAiInputPreparationService
{
    public async Task<AiInputPreparationResult> PrepareAsync(int documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentId);
        if (documents is IPolicyDocumentSnapshotReader snapshotReader)
        {
            var snapshot = await snapshotReader.ReadAiSnapshotAsync(documentId, cancellationToken);
            if (snapshot.Document is null) return new(AiInputEligibility.DocumentNotFound);
            if (snapshot.Document.Id != documentId) return new(AiInputEligibility.InvalidPageRecords);
            return Prepare(snapshot.Document, snapshot.Pages, cancellationToken);
        }
        // Compatibility path for alternate document readers: reject metadata changes
        // during the read. The SQL Server implementation uses a serializable snapshot.
        var document = await documents.GetByIdAsync(documentId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (document is null) return new(AiInputEligibility.DocumentNotFound);
        if (document.Id != documentId) return new(AiInputEligibility.InvalidPageRecords);
        if (!IsFinished(document)) return new(AiInputEligibility.ProcessingIncomplete);
        var pages = await documents.GetPagesAsync(documentId, cancellationToken);
        var current = await documents.GetByIdAsync(documentId, cancellationToken);
        if (current != document) return new(AiInputEligibility.InvalidPageRecords);
        return Prepare(document, pages, cancellationToken);
    }

    private static bool IsFinished(PolicyDocumentDto document) =>
        document.ProcessingStatus is "Completed" or "CompletedHybrid" or "PartiallyCompleted";

    // Pure preparation seam for tests; does not mutate persisted document or page DTOs.
    public static AiInputPreparationResult Prepare(PolicyDocumentDto document,
        IReadOnlyList<PolicyDocumentPageDto> pages, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsFinished(document)) return new(AiInputEligibility.ProcessingIncomplete);
        if (document.Id <= 0 || document.PageCount is not > 0 ||
            pages.Count != document.PageCount.Value ||
            pages.Any(p => p is null || p.PolicyDocumentId != document.Id ||
                p.PageNumber <= 0 || p.PageNumber > document.PageCount.Value ||
                p.ExtractedText is null ||
                p.QualityStatus is not ("Good" or "NeedsReview" or "Missing" or "NotEvaluated")) ||
            pages.Select(p => p.PageNumber).Distinct().Count() != pages.Count)
            return new(AiInputEligibility.InvalidPageRecords);

        var prepared = new List<AiExtractionPage>(pages.Count);
        int usable = 0, missing = 0, redacted = 0;
        bool review = document.ProcessingStatus == "PartiallyCompleted";
        try
        {
            foreach (var page in pages.OrderBy(p => p.PageNumber))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = PolicyPrivacy.NormalizeSource(page.ExtractionSource);
                var quality = page.QualityStatus;
                var text = "";
                if (quality != "Missing" && !string.IsNullOrWhiteSpace(page.ExtractedText))
                {
                    text = PolicyPrivacy.MaskText(page.ExtractedText,
                        document.PolicyNumber, document.PolicyholderName);
                    if (!string.Equals(text, page.ExtractedText, StringComparison.Ordinal))
                    {
                        redacted++;
                        if (quality == "Good") quality = "NeedsReview";
                    }
                }
                if (!text.Replace("[REDACTED]", "", StringComparison.OrdinalIgnoreCase).Any(char.IsLetterOrDigit))
                {
                    quality = "Missing";
                    text = "";
                    missing++;
                }
                else
                {
                    usable++;
                    if ((source is "Other" or "None" || document.ProcessingStatus == "PartiallyCompleted") && quality == "Good")
                        quality = "NeedsReview";
                }
                review |= quality != "Good";
                prepared.Add(new(page.PageNumber, text, quality, source));
            }
        }
        catch (AiExtractionException ex) when (ex.Kind == AiFailureKind.RequestRejected)
        {
            return new(AiInputEligibility.PrivacyPreparationFailed);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (usable == 0) return new(AiInputEligibility.NoUsableText, null, usable, missing, redacted);
        // Retain only a digest of the original snapshot so even edits to masked
        // content invalidate old approval. It is not part of the outbound data.
        var sourceFingerprint = OpenAiPayloadPreparation.Hash(JsonSerializer.Serialize(new
        {
            document.Id, document.InsurancePolicyId, document.PolicyNumber, document.PolicyholderName,
            document.ProcessingStatus, document.PageCount, document.UploadedUtc,
            Pages = pages.OrderBy(p => p.PageNumber).Select(p => new
            {
                p.PageNumber, p.ExtractedText, p.QualityStatus, p.ExtractionSource
            })
        }));
        var request = new AiPolicyExtractionRequest(document.Id, prepared.AsReadOnly(),
            SourceFingerprint: sourceFingerprint);
        AiExtractionContractValidator.ValidateRequest(request);
        return new(review ? AiInputEligibility.ReadyWithReview : AiInputEligibility.Ready,
            request, usable, missing, redacted);
    }
}
