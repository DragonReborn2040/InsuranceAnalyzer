namespace InsuranceAnalyzer.Core.Entities.Ai;

// Non-content anti-replay tombstone. Intentionally no FK: deleting a document
// or run must not restore a previously consumed one-time approval identity.
public sealed class AiAuthorizationConsumption
{
    public string ApprovalHash { get; set; } = string.Empty;
    public long RunId { get; set; }
    public DateTime ConsumedUtc { get; set; }
    public bool ReextractionAuthorized { get; set; }
}
