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
        var document = await documents.GetByIdAsync(documentId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (document is null) return new(AiInputEligibility.DocumentNotFound);
        if (document.Id != documentId) return new(AiInputEligibility.InvalidPageRecords);
        if (!IsFinished(document)) return new(AiInputEligibility.ProcessingIncomplete);
        var pages = await documents.GetPagesAsync(documentId, cancellationToken);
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
        var request = new AiPolicyExtractionRequest(document.Id, prepared.AsReadOnly());
        AiExtractionContractValidator.ValidateRequest(request);
        return new(review ? AiInputEligibility.ReadyWithReview : AiInputEligibility.Ready,
            request, usable, missing, redacted);
    }
}
