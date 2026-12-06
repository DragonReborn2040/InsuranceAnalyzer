using System.Text.RegularExpressions;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Application.Documents.Extraction;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Best-effort pattern masking, not an anonymization guarantee. Preserve physical
// pages and use the masked text as the only permissible evidence source.
public static class PolicyPrivacy
{
    private static readonly Regex Sensitive = new(
        @"(?im)\b(?:policy\s*(?:number|no\.?|#)|(?:policyholder|insured|nominee|proposer)(?:\s+name)?|name\s+of\s+(?:insured|policyholder|nominee)|address|date\s+of\s+birth|dob|aadhaar|pan|(?:bank\s+)?account\s*(?:number|no\.?))\s*[:=]\s*[^\r\n]+|\b[A-Z]{5}[0-9]{4}[A-Z]\b|\b\d{4}[ -]\d{4}[ -]\d{4}\b|\b[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}\b|(?:\+91[ -]?)?\b[6-9]\d{9}\b",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static string NormalizeSource(string? source) => source switch
    {
        nameof(DocumentExtractionSource.PdfPig) => nameof(DocumentExtractionSource.PdfPig),
        nameof(DocumentExtractionSource.PaddleOcr) or "PaddleOCR" => nameof(DocumentExtractionSource.PaddleOcr),
        nameof(DocumentExtractionSource.None) => nameof(DocumentExtractionSource.None),
        "OCR" => "OCR",
        _ => "Other"
    };

    // Identifiers are local-only. Escape literal regex metacharacters and allow
    // whitespace wrapping between name/identifier segments. Never interpolate
    // identifier values into exceptions, telemetry, or the outbound metadata.
    public static string MaskText(string text, params string?[] knownIdentifiers)
    {
        try
        {
            foreach (var identifier in knownIdentifiers
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => x.Length))
            {
                var literal = string.Join(@"\s+", identifier.Split((char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
                text = Regex.Replace(text, @"(?<![\p{L}\p{N}])" + literal + @"(?![\p{L}\p{N}])",
                    "[REDACTED]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1));
            }
            return Sensitive.Replace(text, "[REDACTED]");
        }
        catch (RegexMatchTimeoutException)
        {
            throw new AiExtractionException(AiFailureKind.RequestRejected);
        }
    }

    public static AiPolicyExtractionRequest Redact(AiPolicyExtractionRequest request)
    {
        try
        {
            return request with { Pages = request.Pages.Select(p => p with {
                Text = p.QualityStatus == "Missing" ? "" : MaskText(p.Text),
                ExtractionSource = NormalizeSource(p.ExtractionSource)
            }).ToArray() };
        }
        catch (RegexMatchTimeoutException)
        {
            throw new AiExtractionException(AiFailureKind.RequestRejected);
        }
    }
}
