namespace InsuranceAnalyzer.Core.Entities.Ai;

// Metadata for an explicit positive approval. Hash the complete fingerprint; this row is not a reusable authorization token.
public sealed class AiExtractionAuthorization
{
    public long RunId { get; set; }
    public string ApprovedFingerprintHash { get; set; } = string.Empty;
    public string AuthorizedBy { get; set; } = string.Empty;
    public string ConsentVersion { get; set; } = string.Empty;
    public DateTime AuthorizedUtc { get; set; }
    public DateTime? ExpiresUtc { get; set; }
}
