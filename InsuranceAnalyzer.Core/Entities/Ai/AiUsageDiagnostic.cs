namespace InsuranceAnalyzer.Core.Entities.Ai;

// Provider usage and estimated cost; null usage means unavailable, not zero.
public sealed class AiUsageDiagnostic
{
    public long RunId { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public int? CachedInputTokens { get; set; }
    public int? TotalTokens { get; set; }
    public decimal EstimatedMaximumUsd { get; set; }
    public decimal? ReportedCostUsd { get; set; }
}
