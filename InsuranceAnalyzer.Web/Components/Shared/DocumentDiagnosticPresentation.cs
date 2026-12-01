
using InsuranceAnalyzer.Application.Documents;

namespace InsuranceAnalyzer.Web.Components.Shared;

public static class DocumentDiagnosticPresentation
{
    public sealed record Item(
        string Label,
        string Value,
        DiagnosticSeverity Severity);

    public static IReadOnlyList<Item> Create(
        PolicyDocumentDto document,
        DocumentDetailsProjection.Result details)
    {
        var complete = details.UsesPersistedDiagnostics;

        var incomplete =
            details.HasIncompletePersistedDiagnostics;

        var unavailable = incomplete
            ? "Unknown (incomplete)"
            : "Unknown (legacy)";

        var notEvaluated = incomplete
            ? "Incomplete"
            : "Not evaluated";

        var unavailableSeverity = incomplete
            ? DiagnosticSeverity.Warning
            : DiagnosticSeverity.Neutral;

        var hasProcessingError =
            !string.IsNullOrWhiteSpace(
                document.ProcessingError);

        var extraction = GetExtractionResult(
            document,
            details);

        var ocr = GetOcrResult(details);

        return
        [
            extraction,

            new Item(
                "Pages detected",
                document.PageCount?.ToString("N0")
                    ?? "Unknown",
                document.PageCount is > 0
                    ? DiagnosticSeverity.Success
                    : DiagnosticSeverity.Neutral),

            new Item(
                "Characters extracted",
                incomplete
                    ? $"{details.CharacterCount:N0} (available)"
                    : details.CharacterCount.ToString("N0"),
                incomplete
                    ? DiagnosticSeverity.Warning
                    : details.CharacterCount > 0
                        ? DiagnosticSeverity.Success
                        : document.ProcessingStatus == "Failed"
                            ? DiagnosticSeverity.Failure
                            : DiagnosticSeverity.Warning),

            new Item(
                "OCR attempted",
                complete
                    ? $"{details.OcrAttemptedCount} page(s)"
                    : unavailable,
                complete
                    ? DiagnosticSeverity.Neutral
                    : unavailableSeverity),

            ocr,

            new Item(
                "Needs review",
                complete
                    ? $"{details.NeedsReviewCount} page(s)"
                    : notEvaluated,
                !complete
                    ? unavailableSeverity
                    : details.NeedsReviewCount > 0
                        ? DiagnosticSeverity.Warning
                        : DiagnosticSeverity.Success),

            new Item(
                "Missing text",
                complete
                    ? $"{details.MissingCount} page(s)"
                    : notEvaluated,
                !complete
                    ? unavailableSeverity
                    : details.MissingCount > 0
                        ? DiagnosticSeverity.Failure
                        : DiagnosticSeverity.Success),

            new Item(
                "Quality warnings",
                complete
                    ? details.WarningCount.ToString("N0")
                    : notEvaluated,
                !complete
                    ? unavailableSeverity
                    : details.WarningCount > 0
                        ? DiagnosticSeverity.Warning
                        : DiagnosticSeverity.Success),

            new Item(
                "Processing errors",
                hasProcessingError
                    ? "Yes"
                    : "None recorded",
                hasProcessingError
                    ? DiagnosticSeverity.Failure
                    : DiagnosticSeverity.Neutral)
        ];
    }

    private static Item GetExtractionResult(
        PolicyDocumentDto document,
        DocumentDetailsProjection.Result details)
    {
        var (value, severity) =
            document.ProcessingStatus switch
            {
                "Failed" => (
                    "Failed",
                    DiagnosticSeverity.Failure),

                "PartiallyCompleted" => (
                    "Partially successful",
                    DiagnosticSeverity.Warning),

                "Completed" or "CompletedHybrid"
                    when details.HasIncompletePersistedDiagnostics
                    => (
                        "Incomplete diagnostics",
                        DiagnosticSeverity.Warning),

                "Completed" or "CompletedHybrid"
                    when details.CharacterCount > 0
                    => (
                        "Successful",
                        DiagnosticSeverity.Success),

                "Completed" or "CompletedHybrid" => (
                    "No text available",
                    DiagnosticSeverity.Warning),

                "NeedsOcr" => (
                    "OCR required",
                    DiagnosticSeverity.Warning),

                _ => (
                    document.ProcessingStatus ?? "Unknown",
                    DiagnosticSeverity.Neutral)
            };

        return new Item(
            "Text extraction",
            value,
            severity);
    }

    private static Item GetOcrResult(
        DocumentDetailsProjection.Result details)
    {
        const string label = "OCR text accepted";

        if (details.HasIncompletePersistedDiagnostics)
        {
            return new Item(
                label,
                "Unknown (incomplete)",
                DiagnosticSeverity.Warning);
        }

        if (!details.UsesPersistedDiagnostics)
        {
            return new Item(
                label,
                "Unknown (legacy)",
                DiagnosticSeverity.Neutral);
        }

        var attempted = details.OcrAttemptedCount;

        var accepted = details.OcrSuccessCount;

        // A defensive check for inconsistent diagnostics.
        if (accepted > attempted)
        {
            return new Item(
                label,
                "Inconsistent counts",
                DiagnosticSeverity.Warning);
        }

        if (attempted == 0)
        {
            return new Item(
                label,
                "Not required",
                DiagnosticSeverity.Neutral);
        }

        var value =
            $"{accepted} of {attempted} page(s)";

        if (accepted == attempted)
        {
            return new Item(
                label,
                value,
                DiagnosticSeverity.Success);
        }

        // OCR may not be selected because the page's
        // original native text was preserved.
        var retainedNativeText = details.Pages.Any(
            page => page.OcrAttempted == true &&
                    string.Equals(
                        page.Source,
                        "PdfPig",
                        StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(page.Text));

        if (accepted == 0 && !retainedNativeText)
        {
            return new Item(
                label,
                value,
                DiagnosticSeverity.Failure);
        }

        return new Item(
            label,
            value,
            DiagnosticSeverity.Warning);
    }

    public static DiagnosticSeverity GetWarningSeverity(
        string? severity)
    {
        return severity?.ToUpperInvariant() switch
        {
            "ERROR" => DiagnosticSeverity.Failure,
            "WARNING" => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Neutral
        };
    }
}
