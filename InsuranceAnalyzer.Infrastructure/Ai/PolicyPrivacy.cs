using System.Text.RegularExpressions;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Best-effort pattern masking, not an anonymization guarantee. Preserve physical
// pages and use the masked text as the only permissible evidence source.
public static class PolicyPrivacy
{
    private static readonly Regex Sensitive = new(
        @"(?im)\b(?:policy\s*(?:number|no\.?|#)|(?:policyholder|insured|nominee|proposer)(?:\s+name)?|name\s+of\s+(?:insured|policyholder|nominee)|address|date\s+of\s+birth|dob|aadhaar|pan|(?:bank\s+)?account\s*(?:number|no\.?))\s*[:=]\s*[^\r\n]+|\b[A-Z]{5}[0-9]{4}[A-Z]\b|\b\d{4}[ -]\d{4}[ -]\d{4}\b|\b[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}\b|(?:\+91[ -]?)?\b[6-9]\d{9}\b",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static AiPolicyExtractionRequest Redact(AiPolicyExtractionRequest request)
    {
        try
        {
            return request with { Pages = request.Pages.Select(p => p with {
                Text = p.QualityStatus == "Missing" ? "" : Sensitive.Replace(p.Text, "[REDACTED]"),
                ExtractionSource = p.ExtractionSource is "PdfPig" or "OCR" or "PaddleOCR" ? p.ExtractionSource : "Other"
            }).ToArray() };
        }
        catch (RegexMatchTimeoutException)
        {
            throw new AiExtractionException(AiFailureKind.RequestRejected);
        }
    }
}
