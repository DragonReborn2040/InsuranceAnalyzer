namespace InsuranceAnalyzer.Core.Entities.Ai;

// Versioned, normalized AI proposal (including uncertainty and excerpts), never human-verified data. Usage is stored separately.
public sealed class AiExtractionResult
{
    public long RunId { get; set; }
    // Completed is a technical extraction status, never a human approval.
    public string ExtractionStatus { get; set; } = string.Empty;
    public int ContractVersion { get; set; }
    public string ProposalJson { get; set; } = string.Empty;
    // False = local screen did not run; true with zero flags = screen ran.
    public bool QualityReviewPerformed { get; set; }
}
